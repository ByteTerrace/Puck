using Puck.Abstractions.Machines;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;
using Puck.World.Transpiler.Lowering;

namespace Puck.World.Transpiler.Validation;

/// <summary>The source tier of one <c>.puck</c> source's diagnosis: what its compile reported, and what the semantic
/// tier needs to go on.</summary>
/// <param name="Diagnostics">What the parse, the import walk, the lowering and the lint reported.</param>
/// <param name="Document">The parsed tree (with its imported module declarations, for a world source), or
/// <see langword="null"/> when the source did not parse.</param>
/// <param name="Compilation">The world compilation, or <see langword="null"/> for a source in another vocabulary or
/// one that did not parse.</param>
/// <param name="SourcePath">The file the text came from, or <see langword="null"/>.</param>
public sealed record WorldSourceDiagnosis(DiagnosticBag Diagnostics, DocumentNode? Document, WorldCompilation? Compilation, string? SourcePath) {
    /// <summary>Gets whether the semantic tier has anything to check: a world source that compiled without an error
    /// and lowered to at least one document.</summary>
    public bool HasSemanticTier => (
        (Compilation is { } compilation) &&
        !Diagnostics.HasErrors &&
        ((compilation.Worlds.Count > 0) || (compilation.Json is not null))
    );
}
/// <summary>What a whole-source check (<c>puck lint</c>, <c>puck compile --validate</c>) adds to the semantic tier for a
/// root a running World starts: each <c>test</c> block's expectations compiled over the composed world, as installing the
/// test world compiles them, and every document the root's references reach admitted as the World admits it
/// (<see cref="WorldSemanticValidator.ValidateRuntimeReach"/>). An editor's diagnosis leaves them out: admitting every
/// reached document costs as much as the documents it reaches.</summary>
/// <param name="Held">The full paths of documents held out of every validation but their own; a reference that reaches
/// one is refused.</param>
/// <param name="HeldBy">What holds the <paramref name="Held"/> documents, named in each refusal.</param>
public sealed record WorldReachChecks(IReadOnlyCollection<string> Held, string HeldBy);
/// <summary>Everything an author is told about one <c>.puck</c> source: what the parse, the lowering, the lint, the
/// engine's own validation of the composed world, and the reference lint each report. <c>puck lint</c> and the
/// language server both publish exactly this, so a refusal one reports is a refusal the other reports.</summary>
/// <remarks>The diagnosis runs in two tiers. The source tier (<see cref="DiagnoseSource"/>) is the compile: parse,
/// import walk, lowering and the syntax lint, which read the source and the modules it imports. The semantic tier
/// (<see cref="DiagnoseSemantic"/>) composes the world through its basis and runtime imports and runs the engine's
/// validation and the reference lint over it; it runs only when the source tier reported no error, and costs as much
/// as the composed world is large. <see cref="Diagnose"/> is both.</remarks>
public static class WorldSourceDiagnostics {
    /// <summary>Diagnoses <paramref name="source"/> through both tiers.</summary>
    /// <param name="source">The source text.</param>
    /// <param name="sourcePath">The file the text came from, or <see langword="null"/> for a buffer that has none.
    /// A source with no path cannot compose a <c>basis</c> or an import, so a document naming either is validated
    /// no further than its lowering.</param>
    /// <param name="vocabularies">Resolves the vocabulary the source is written in from its declared schema; the
    /// world vocabulary alone when omitted.</param>
    /// <param name="foreign">Diagnoses a document written in another vocabulary, returning
    /// <see langword="true"/> when it supplied that document's diagnostics.</param>
    /// <param name="machines">The deployment's machine vocabulary.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for composition under
    /// <paramref name="machines"/>.</param>
    /// <param name="cancellationToken">Cancels evaluation and expansion.</param>
    /// <param name="session">The compile session the source compiles through; <see cref="WorldCompileSession.Shared"/>
    /// when omitted.</param>
    /// <param name="libraries">Collects which library declarations the source declares and reads, for a lint over
    /// several sources; <see langword="null"/> collects nothing.</param>
    /// <param name="reach">The runtime-reach checks a whole-source check adds (<see cref="WorldReachChecks"/>);
    /// <see langword="null"/> runs none.</param>
    /// <returns>Every diagnostic, in the order the stages ran.</returns>
    public static DiagnosticBag Diagnose(
        string source,
        string? sourcePath = null,
        DocumentVocabularyResolver? vocabularies = null,
        Func<DocumentNode, string?, DiagnosticBag, bool>? foreign = null,
        IMachineValidationCatalog? machines = null,
        string catalogFingerprint = "",
        CancellationToken cancellationToken = default,
        WorldCompileSession? session = null,
        PuckLibraryUse? libraries = null,
        WorldReachChecks? reach = null
    ) {
        var diagnosis = DiagnoseSource(
            cancellationToken: cancellationToken,
            foreign: foreign,
            session: session,
            source: source,
            sourcePath: sourcePath,
            vocabularies: vocabularies
        );

        if ((libraries is not null) && (sourcePath is not null) && (diagnosis is { Document: { } document, Compilation: { } compilation })) {
            libraries.Add(document: document, library: !compilation.EmitsDocument, sourcePath: sourcePath);
        }

        diagnosis.Diagnostics.AddRange(diagnostics: DiagnoseSemantic(
            cancellationToken: cancellationToken,
            catalogFingerprint: catalogFingerprint,
            diagnosis: diagnosis,
            machines: machines,
            reach: reach
        ));

        return diagnosis.Diagnostics;
    }
    /// <summary>Runs the source tier: parse, import walk, lowering and syntax lint. A source in another vocabulary is
    /// parsed with that vocabulary and handed to <paramref name="foreign"/>, whose diagnostics are its whole
    /// diagnosis.</summary>
    /// <param name="source">The source text.</param>
    /// <param name="sourcePath">The file the text came from, or <see langword="null"/>.</param>
    /// <param name="vocabularies">Resolves the source's vocabulary; the world vocabulary alone when omitted.</param>
    /// <param name="foreign">Diagnoses a document written in another vocabulary.</param>
    /// <param name="cancellationToken">Cancels evaluation and expansion.</param>
    /// <param name="session">The compile session the source compiles through (<see cref="WorldCompileSession.CompileBuffer"/>,
    /// so an unchanged buffer diagnosed again compiles once); <see cref="WorldCompileSession.Shared"/> when
    /// omitted.</param>
    /// <returns>The source tier's diagnosis, carrying the compilation the semantic tier reads.</returns>
    public static WorldSourceDiagnosis DiagnoseSource(
        string source,
        string? sourcePath = null,
        DocumentVocabularyResolver? vocabularies = null,
        Func<DocumentNode, string?, DiagnosticBag, bool>? foreign = null,
        CancellationToken cancellationToken = default,
        WorldCompileSession? session = null
    ) {
        ArgumentNullException.ThrowIfNull(argument: source);

        var vocabulary = (vocabularies?.Resolve(source: source) ?? WorldDocumentVocabulary.Instance);

        if (vocabulary is not WorldDocumentVocabulary worldVocabulary) {
            var foreignDiagnostics = new DiagnosticBag();
            var parsed = PuckParser.ParseDocumentWithDiagnostics(
                diagnostics: foreignDiagnostics,
                source: source,
                vocabulary: vocabulary
            ).Value;

            if (parsed is not null) {
                _ = foreign?.Invoke(
                    arg1: parsed,
                    arg2: sourcePath,
                    arg3: foreignDiagnostics
                );
                SourceAcknowledgements.Of(document: parsed, sourcePath: sourcePath).Acknowledge(diagnostics: foreignDiagnostics);
            }

            return new WorldSourceDiagnosis(
                Compilation: null,
                Diagnostics: foreignDiagnostics,
                Document: parsed,
                SourcePath: sourcePath
            );
        }

        // Source modules must be present before world instances are expanded. Reference lint also composes
        // runtime basis/import documents, which are distinct from these compile-time module declarations. The
        // compilation's diagnostics are this diagnosis's own, so the lint reports into them.
        var compilation = (session ?? WorldCompileSession.Shared).CompileBuffer(
            cancellationToken: cancellationToken,
            source: source,
            sourcePath: sourcePath,
            vocabulary: worldVocabulary
        );
        var diagnostics = compilation.Diagnostics;

        if (compilation.Document is not null) {
            PuckLinter.Lint(
                diagnostics: diagnostics,
                document: compilation.Document,
                library: !compilation.EmitsDocument
            );
            compilation.Acknowledgements.Acknowledge(diagnostics: diagnostics);
        }

        return new WorldSourceDiagnosis(
            Compilation: ((compilation.Document is null)
                ? null
                : compilation
            ),
            Diagnostics: diagnostics,
            Document: compilation.Document,
            SourcePath: sourcePath
        );
    }
    /// <summary>Runs the semantic tier over a source tier's compilation: the engine's validation of the composed world
    /// and the reference lint, each composing the world through its basis and runtime imports. Nothing runs when the
    /// source tier reported an error (<see cref="WorldSourceDiagnosis.HasSemanticTier"/>).</summary>
    /// <param name="diagnosis">The source tier's diagnosis.</param>
    /// <param name="machines">The deployment's machine vocabulary.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for composition under
    /// <paramref name="machines"/>.</param>
    /// <param name="cancellationToken">Cancels the tier between its stages.</param>
    /// <param name="reach">The runtime-reach checks a whole-source check adds (<see cref="WorldReachChecks"/>), run on
    /// each root whose composed validation passed; <see langword="null"/> runs none.</param>
    /// <returns>The semantic tier's diagnostics alone; the source tier's are left as they were.</returns>
    public static DiagnosticBag DiagnoseSemantic(
        WorldSourceDiagnosis diagnosis,
        IMachineValidationCatalog? machines = null,
        string catalogFingerprint = "",
        CancellationToken cancellationToken = default,
        WorldReachChecks? reach = null
    ) {
        ArgumentNullException.ThrowIfNull(argument: diagnosis);

        var diagnostics = new DiagnosticBag();

        if (!diagnosis.HasSemanticTier) {
            return diagnostics;
        }

        var compilation = diagnosis.Compilation!;
        var sourcePath = diagnosis.SourcePath;
        var sourceCompilation = Composition.WorldCompiledSource.From(compilation: compilation);
        // What a running World would also refuse of a validated root, as compile --validate checks it, once the root's
        // own validation found nothing.
        void Reach(System.Text.Json.Nodes.JsonObject lowered, System.Text.Json.Nodes.JsonObject composed, IReadOnlyList<WorldTestWorld> tests, SourceMap? map, string path) {
            if ((reach is not null) && !diagnostics.HasErrors && WorldSemanticValidator.IsRootDocument(loweredJson: lowered)) {
                WorldSemanticValidator.ValidateRuntimeReach(catalogFingerprint: catalogFingerprint, composedRoot: composed, diagnostics: diagnostics, held: reach.Held, heldBy: reach.HeldBy,
                    known: compilation.DocumentNames(sourcePath: path), loweredRoot: lowered, machines: machines, sourceMap: map, sourcePath: path, tests: tests);
            }
        }

        if (compilation.Worlds.Count > 0) {
            foreach (var output in compilation.Worlds) {
                cancellationToken.ThrowIfCancellationRequested();

                if (sourcePath is not null) {
                    if (WorldSemanticValidator.ValidateComposedWorld(
                        catalogFingerprint: catalogFingerprint,
                        diagnostics: diagnostics,
                        loweredJson: output.Json,
                        machines: machines,
                        sourceCompilation: sourceCompilation,
                        sourceMap: output.SourceMap,
                        sourcePath: sourcePath
                    ) is { } composedWorld) {
                        Reach(composed: composedWorld, lowered: output.Json, map: output.SourceMap, path: sourcePath, tests: output.TestWorlds);
                        PuckLinter.LintReferences(catalogFingerprint: catalogFingerprint, composed: composedWorld, diagnostics: diagnostics, document: output.Json, machines: machines, sourceMap: output.SourceMap, sourcePath: sourcePath);
                    }
                } else if (output.Json["imports"] is null) {
                    WorldSemanticValidator.ValidateWorld(output.Json, output.SourceMap, diagnostics, machines: machines, catalogFingerprint: catalogFingerprint);
                }
            }
            return Acknowledged(compilation: compilation, diagnostics: diagnostics);
        }

        var json = compilation.Json!;
        var sourceMap = compilation.SourceMap;
        var composes = (json["imports"] is not null);

        if (sourcePath is null) {
            if (!composes && WorldSemanticValidator.IsRootDocument(loweredJson: json)) {
                _ = WorldSemanticValidator.ValidateWorld(
                    catalogFingerprint: catalogFingerprint,
                    diagnostics: diagnostics,
                    loweredJson: json,
                    machines: machines,
                    sourceMap: sourceMap
                );
            }

            return Acknowledged(compilation: compilation, diagnostics: diagnostics);
        }

        // The source composes once, and a refused composition is reported once (PUCK035); the validation and the
        // reference lint both read the one composed document.
        if (WorldSemanticValidator.ValidateComposedWorld(
            catalogFingerprint: catalogFingerprint,
            diagnostics: diagnostics,
            loweredJson: json,
            machines: machines,
            sourceCompilation: sourceCompilation,
            sourceMap: sourceMap,
            sourcePath: sourcePath
        ) is { } composed) {
            cancellationToken.ThrowIfCancellationRequested();
            Reach(composed: composed, lowered: json, map: sourceMap, path: sourcePath, tests: compilation.TestWorlds);
            PuckLinter.LintReferences(
                catalogFingerprint: catalogFingerprint,
                composed: composed,
                diagnostics: diagnostics,
                document: json,
                machines: machines,
                sourceMap: sourceMap,
                sourcePath: sourcePath
            );
        }

        return Acknowledged(compilation: compilation, diagnostics: diagnostics);
    }
    // A finding the source itself, or a library it imports, acknowledges with an `allow` line is not reported; the
    // locator already dropped one a basis or an import document acknowledges.
    private static DiagnosticBag Acknowledged(WorldCompilation compilation, DiagnosticBag diagnostics) {
        compilation.Acknowledgements.Acknowledge(diagnostics: diagnostics);

        return diagnostics;
    }
}
