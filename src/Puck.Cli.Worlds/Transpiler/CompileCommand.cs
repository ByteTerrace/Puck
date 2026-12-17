using System.CommandLine;
using System.Text.Json.Nodes;
using Puck.Abstractions.Documents;
using Puck.Cli.Format;
using Puck.GamingBricks.Forge;
using Puck.GamingBricks.Transpiler;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;
using Puck.World.Transpiler;
using Puck.World;

namespace Puck.Cli.Transpiler;

/// <summary>
/// The <c>puck compile</c> verb: compiles <c>.puck</c> DSL sources into canonical JSON definitions in input order,
/// validating each against the engine's schema as it goes, and writes each world document's compiled world
/// (<c>Puck.World.CompiledWorld</c>) beside it; a <c>.world.json</c> document given as a path contributes its compiled
/// world alone. A check that writes nothing is <c>puck lint</c>'s; laying a worlds tree out as a bootable package is
/// <c>puck assemble worlds</c>'. The edit loop is the running World's source watch and the editor's language server, not
/// this verb.
/// </summary>
public static partial class CompileCommand {
    public static int Run(
        string path,
        string? output,
        bool strict,
        bool updateAssets = false,
        IDictionary<string, string>? written = null,
        int budgetLines = 0,
        Puck.State.Rules.RuleCostCalibration? ruleCalibration = null
    ) {
        var fullPath = Path.GetFullPath(path: path);

        if (!File.Exists(path: fullPath)) {
            Console.Error.WriteLine(value: $"error: Source file not found: '{CliPaths.ToDisplay(fullPath: fullPath)}'");
            return 2;
        }

        var outputPath = ((output is not null)
            ? Path.GetFullPath(path: output)
            : null
        );

        if (WorldDocumentName.IsDocumentFile(path: fullPath)) {
            if (updateAssets) {
                return CliExit.Refuse(verb: "compile", what: CliPaths.ToDisplay(fullPath: fullPath), why: "--update-assets applies to .puck sources; a world document compiles only to its compiled world.");
            }

            return CompileDocument(
                besidePath: (outputPath ?? fullPath),
                documentPath: fullPath,
                written: written
            );
        }

        return ExecuteCompilation(
            budgetLines: budgetLines,
            outputPath: outputPath,
            ruleCalibration: ruleCalibration,
            sourcePath: fullPath,
            strict: strict,
            updateAssets: updateAssets,
            written: written
        );
    }

    private static int ExecuteCompilation(
        string sourcePath,
        string? outputPath,
        bool strict,
        bool updateAssets = false,
        IDictionary<string, string>? written = null,
        int budgetLines = 0,
        Puck.State.Rules.RuleCostCalibration? ruleCalibration = null
    ) {
        var diagnostics = new DiagnosticBag();
        string sourceText;

        try {
            sourceText = File.ReadAllText(path: sourcePath);
        } catch (Exception ex) {
            Console.Error.WriteLine(value: $"error: Could not read source file '{CliPaths.ToDisplay(fullPath: sourcePath)}': {ex.Message}");
            return 2;
        }

        // The document's own `schema:` line picks the vocabulary that knows what its sections mean. The language is
        // the same either way; only the lowering differs.
        var vocabulary = CliVocabularyResolver.Instance.Resolve(source: sourceText);
        var isCartridge = ReferenceEquals(
            objA: vocabulary,
            objB: CartridgeVocabulary.Instance
        );
        var sourceMap = new SourceMap();
        var imports = ImportHandling.Validate;

        if (!isCartridge) {
            return ExecuteWorldCompilation(budgetLines: budgetLines, imports: imports, outputPath: outputPath, ruleCalibration: ruleCalibration, source: sourceText, sourcePath: sourcePath, strict: strict, updateAssets: updateAssets, written: written);
        }
        if (updateAssets) {
            return CliExit.Refuse(verb: "compile", what: "--update-assets", why: "applies to world asset references; cartridge sources do not use a world asset lock.");
        }

        var (effectiveAst, loweredJson) = CompileSource(
            diagnostics: diagnostics,
            imports: imports,
            sourceMap: sourceMap,
            sourcePath: sourcePath,
            sourceText: sourceText,
            vocabulary: vocabulary
        );

        if (effectiveAst is null) {
            PrintDiagnostics(
                diagnostics: diagnostics,
                filePath: sourcePath,
                sourceText: sourceText
            );
            return 1;
        }

        var jsonObject = (loweredJson ?? new JsonObject());
        var jsonBytes = CanonicalJsonDocument.Serialize(node: jsonObject);

        // A module is a fragment whichever root imports it supplies fields for, so validating one as a cartridge
        // reports refusals that belong to that root, not to this file. `lint` applies the same rule.
        if (!diagnostics.HasErrors && !CartridgeLanguageServices.IsModule(document: jsonObject)) {
            CartridgeLanguageServices.Validate(
                jsonObject,
                sourceMap,
                diagnostics,
                effectiveAst.Span
            );
        }

        SourceAcknowledgements.Of(document: effectiveAst, sourcePath: sourcePath).Acknowledge(diagnostics: diagnostics);
        PrintDiagnostics(
            diagnostics: diagnostics,
            filePath: sourcePath,
            sourceText: sourceText
        );

        var hasErrors = diagnostics.HasErrors;
        var hasWarnings = diagnostics.HasWarnings;

        if (
            hasErrors ||
            (strict && hasWarnings)
        ) {
            var errCount = diagnostics.Count(predicate: d => (d.Severity == DiagnosticSeverity.Error));
            var warnCount = diagnostics.Count(predicate: d => (d.Severity == DiagnosticSeverity.Warning));

            Console.Error.WriteLine(value: $"Compilation failed with {errCount} error(s) and {warnCount} warning(s).");
            return 1;
        }

        try {
            outputPath ??= Path.ChangeExtension(
                extension: (isCartridge
                ? ".cartridge.json"
                : WorldDocumentName.DocumentSuffix),
                path: sourcePath
            );
            var outputDirectory = Path.GetDirectoryName(path: outputPath);

            if (
                !string.IsNullOrEmpty(value: outputDirectory) &&
                !Directory.Exists(path: outputDirectory)
            ) {
                Directory.CreateDirectory(path: outputDirectory);
            }

            Puck.Confinement.AtomicFile.WriteAllBytes(
                bytes: jsonBytes,
                path: outputPath
            );
            Console.WriteLine(value: $"Successfully compiled '{Path.GetFileName(path: sourcePath)}' -> '{CliPaths.ToDisplay(fullPath: outputPath)}' ({jsonBytes.Length:N0} bytes).");
            return 0;
        } catch (Exception ex) {
            Console.Error.WriteLine(value: $"error: Failed to write the output of '{CliPaths.ToDisplay(fullPath: sourcePath)}': {ex.Message}");
            return 2;
        }
    }

    // The cartridge vocabulary is `Puck.World.Transpiler`'s peer, so its lowering is not reachable from behind
    // `WorldCompiler`; the stage order is the same one that door runs.
    /// <summary>Compiles <paramref name="sourceText"/> as if it were the file at <paramref name="sourcePath"/>,
    /// through whichever vocabulary its own <c>schema:</c> names. Nothing is written.</summary>
    /// <param name="sourceText">The source to compile.</param>
    /// <param name="sourcePath">The file the text stands for; it roots relative assets, the import walk, and the
    /// embedding lock beside it.</param>
    /// <param name="vocabulary">The vocabulary the source's schema resolves to.</param>
    /// <param name="imports">What the import graph is worth to this compile.</param>
    /// <param name="diagnostics">The bag every stage reports into.</param>
    /// <param name="sourceMap">The map the lowering registers pointers in.</param>
    /// <returns>The lowered document and its JSON, either of which is null when a stage refused.</returns>
    public static (DocumentNode? Document, JsonObject? Json) CompileSource(
        string sourceText,
        string sourcePath,
        IDocumentVocabulary vocabulary,
        ImportHandling imports,
        DiagnosticBag diagnostics,
        SourceMap sourceMap
    ) {
        if (!string.Equals(
            a: (PuckParser.TryReadDocumentSchema(schema: out var schema, source: sourceText)
                ? schema
                : null),
            b: CartridgeDocument.SchemaId,
            comparisonType: StringComparison.Ordinal
        )) {
            var compilation = WorldCompileSession.Shared.Compile(
                diagnostics: diagnostics,
                imports: imports,
                source: sourceText,
                sourceMap: sourceMap,
                sourcePath: sourcePath
            );

            return (compilation.Document, compilation.Json);
        }

        return (CompileCartridge(
            diagnostics: diagnostics,
            imports: imports,
            json: out var cartridgeJson,
            sourceMap: sourceMap,
            sourcePath: sourcePath,
            sourceText: sourceText,
            vocabulary: vocabulary
        ), cartridgeJson);
    }

    private static DocumentNode? CompileCartridge(
        string sourceText,
        string sourcePath,
        IDocumentVocabulary vocabulary,
        ImportHandling imports,
        DiagnosticBag diagnostics,
        SourceMap sourceMap,
        out JsonObject? json
    ) {
        json = null;

        var documentNode = PuckParser.ParseDocumentWithDiagnostics(
            source: sourceText,
            diagnostics: diagnostics,
            vocabulary: vocabulary
        ).Value;

        if (documentNode is null) {
            return null;
        }

        var lowered = ((imports == ImportHandling.Ignore)
            ? CartridgeDocumentEmitter.LowerWithDiagnostics(
                diagnostics: diagnostics,
                document: documentNode,
                sourceMap: sourceMap
            )
            : CartridgeDocumentEmitter.LowerSource(
                diagnostics: diagnostics,
                document: documentNode,
                sourceMap: sourceMap,
                sourcePath: sourcePath,
                sources: Puck.Transpiler.Modules.PuckSourceTable.Shared
            ));

        CompilationMeasurement.Note(path: sourcePath, work: lowered.EvaluationWork);
        json = lowered.Value;
        return documentNode;
    }
    private static void PrintDiagnostics(DiagnosticBag diagnostics, string filePath, string sourceText) {
        if (!diagnostics.Any()) {
            return;
        }

        var report = diagnostics.FormatReport(
            filePath: filePath,
            sourceText: sourceText
        );

        Console.Error.Write(value: report);
    }

    public static Command Create() {
        var pathArgument = new Argument<string[]>(name: "paths") { Arity = ArgumentArity.OneOrMore, Description = "Paths to .puck sources, or .world.json documents to write only the compiled world of, compiled in input order in one process. Stops on the first failure." };
        var outputOption = new Option<string?>(name: "--output", aliases: ["-o", "--out"]) { Description = "Destination JSON path, or destination directory for a source with world declarations; for a .world.json document, the path its compiled world sits beside (or the .puckb file itself). Absent, each document is written beside its source." };
        var strictOption = new Option<bool>(name: "--strict") { Description = "Treat warnings as errors." };
        var measureOption = new Option<bool>(name: "--measure") { Description = "Report compile time, work, allocation and kept record publication." };
        var profileOption = CliOptions.Count(description: "Report the functions and templates whose expansions spent the most evaluation work, this many by inclusive work (their callees' included) and as many by their own; the profiled compiles are served no kept evaluation, so each expansion's work is charged where it is spent.", minimum: 1, name: "--profile");
        var budgetOption = CliOptions.Count(description: "Print each validated world's rule price sheet as world.budget.rules reads it in a running World: the tick's work units, its time on every device against the rules' budget, each module instance's share, and this many of the costliest lines.", minimum: 0, name: "--budget");
        var ruleCalibrationOption = new Option<string?>(name: "--rule-calibration") { Description = "With --budget, price the sheet as though every device the world authors carried this calibration (the JSON `puck bench calibrate rules --output` writes), to read what admission would say before the figures go into the device profiles." };
        var assetsOption = new Option<bool>(name: "--update-assets") { Description = "Explicitly refresh the source's asset hash lock after successful compilation and validation." };
        var command = new Command(
            description: "Compile .puck sources into their validated JSON world or cartridge documents, and each world document into its compiled world (.puckb) beside it.",
            name: "compile"
        ) {
            pathArgument,
            outputOption,
            strictOption,
            measureOption,
            profileOption,
            budgetOption,
            ruleCalibrationOption,
            assetsOption,
        };

        _ = command.HintOption(hint: "Every compile validates. To check without writing, run 'puck lint <path>...'.", foreignOptions: ["--validate", "--check"]);
        _ = command.HintOption(hint: "To package a tree, run 'puck assemble worlds --tree <directory> --output <folder>'.", foreignOptions: ["--tree", "--entry"]);
        _ = command.Examples(
            "puck compile worlds/debug/debug.puck",
            "puck compile worlds/debug/debug.puck --output artifacts/debug.world.json"
        );
        command.Detail(detail: """
            Every compile validates what it writes: a world source's every root is composed and validated (its test blocks'
            expectations compiled, every destination its portals, screens, sky layers and adjacencies reach validated too,
            and one the checkout holds out of validation in build/HeldWorlds.txt refused), and a cartridge source is
            validated against its forge's rules. A document is written only once its source passed. To check a source
            without writing anything, run `puck lint`; to lay a worlds tree out as a bootable package, `puck assemble
            worlds`.

            Exit codes: 0 every source compiled, validated and was written; 1 a source has an error (or, with --strict, a
            warning) or a world does not compile; 2 a source or calibration could not be read or an output could not be
            written.
            """);
        command.Validators.Add(item: result => {
            if ((result.GetValue(option: ruleCalibrationOption) is not null) && (result.GetValue(option: budgetOption) == 0)) {
                result.AddError(errorMessage: "--rule-calibration prices a sheet and requires --budget.");
            } else if ((result.GetValue(argument: pathArgument)?.Length > 1) && (result.GetValue(option: outputOption) is not null)) {
                result.AddError(errorMessage: "--output requires exactly one source file. For several sources, omit --output to write each document beside its source.");
            }
        });
        command.SetAction(action: parseResult => {
            using var publication = WorldCompileSession.PublishKeptAtCommandEnd();
            using var measurement = (parseResult.GetValue(option: measureOption) ? new CompilationMeasurement() : null);
            using var profiling = CompilationProfiling.Start(count: parseResult.GetValue(option: profileOption));
            Puck.State.Rules.RuleCostCalibration? ruleCalibration = null;

            if (parseResult.GetValue(option: ruleCalibrationOption) is { } calibrationPath) {
                try {
                    ruleCalibration = System.Text.Json.JsonSerializer.Deserialize(json: File.ReadAllText(path: calibrationPath), jsonTypeInfo: Puck.World.WorldJsonContext.Default.For<Puck.State.Rules.RuleCostCalibration>());
                } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)) {
                    return CliExit.Refuse(verb: "compile", what: calibrationPath, why: $"is not a rule cost calibration: {error.Message}");
                }
                if ((ruleCalibration?.Refusal() ?? ((ruleCalibration is null) ? "holds no calibration" : null)) is { } refusal) {
                    return CliExit.Refuse(verb: "compile", what: calibrationPath, why: refusal);
                }
            }

            foreach (var path in (parseResult.GetValue(argument: pathArgument) ?? [])) {
                var exitCode = Run(
                    output: parseResult.GetValue(option: outputOption),
                    path: path,
                    strict: parseResult.GetValue(option: strictOption),
                    updateAssets: parseResult.GetValue(option: assetsOption),
                    budgetLines: parseResult.GetValue(option: budgetOption),
                    ruleCalibration: ruleCalibration
                );

                if (exitCode != 0) { return exitCode; }
            }
            return 0;
        });

        return command;
    }
}
