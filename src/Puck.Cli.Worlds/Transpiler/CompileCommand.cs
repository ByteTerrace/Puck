using System.CommandLine;
using System.Text.Json.Nodes;
using Puck.Abstractions.Documents;
using Puck.Cli.Automation;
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
/// The <c>puck compile</c> verb: compiles <c>.puck</c> DSL sources into canonical JSON definitions in input order, and
/// writes each world document's compiled world (<c>Puck.World.CompiledWorld</c>) beside it; a <c>.world.json</c>
/// document given as a path contributes its compiled world alone. Supports resilient diagnostics, dependency
/// resolution and engine schema validation. The edit loop is the running World's source watch and the editor's language
/// server, not this verb.
/// </summary>
public static partial class CompileCommand {
    public static int Run(
        string path,
        string? output,
        bool strict,
        bool validate,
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
            outputPath: outputPath,
            sourcePath: fullPath,
            strict: strict,
            updateAssets: updateAssets,
            validate: validate,
            written: written,
            budgetLines: budgetLines,
            ruleCalibration: ruleCalibration
        );
    }

    private static int ExecuteCompilation(
        string sourcePath,
        string? outputPath,
        bool strict,
        bool validate,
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
            return ExecuteWorldCompilation(imports: imports, outputPath: outputPath, source: sourceText, sourcePath: sourcePath, strict: strict, updateAssets: updateAssets, validate: validate, written: written, budgetLines: budgetLines, ruleCalibration: ruleCalibration);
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
        if (validate && !diagnostics.HasErrors && !CartridgeLanguageServices.IsModule(document: jsonObject)) {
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

            File.WriteAllBytes(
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
        var pathArgument = new Argument<string[]>(name: "paths") { Arity = ArgumentArity.ZeroOrMore, Description = "Paths to .puck sources, or .world.json documents to write only the compiled world of, compiled in input order in one process. Stops on the first failure. Required unless --tree selects every .puck and .world.json under its directory in ordinal order." };
        var outputOption = new Option<string?>(name: "--output") { Description = "Destination JSON path, or destination directory for a source with world declarations; for a .world.json document, the path its compiled world sits beside (or the .puckb file itself)." };
        var strictOption = new Option<bool>(name: "--strict") { Description = "Treat warnings as errors." };
        var validateOption = new Option<bool>(name: "--validate") { Description = "Validate semantic engine schema rules on the emitted document. A world source validated without --output writes nothing." };
        var measureOption = new Option<bool>(name: "--measure") { Description = "Report compile time, work, allocation and kept record publication." };
        var profileOption = CliOptions.Count(description: "Report the functions and templates whose expansions spent the most evaluation work, this many by inclusive work (their callees' included) and as many by their own; the profiled compiles are served no kept evaluation, so each expansion's work is charged where it is spent.", minimum: 1, name: "--profile");
        var budgetOption = CliOptions.Count(description: "With --validate, print each validated world's rule price sheet as world.budget.rules reads it in a running World: the tick's work units, its time on every device against the rules' budget, each module instance's share, and this many of the costliest lines.", minimum: 0, name: "--budget");
        var ruleCalibrationOption = new Option<string?>(name: "--rule-calibration") { Description = "With --budget, price the sheet as though every device the world authors carried this calibration (the JSON `puck bench calibrate rules --output` writes), to read what admission would say before the figures go into the device profiles." };
        var assetsOption = new Option<bool>(name: "--update-assets") { Description = "Explicitly refresh the source's asset hash lock after successful compilation and validation." };
        var treeOption = new Option<string?>(name: "--tree") { Description = "Mirror the sources, which must lie under this directory, into the --output directory outside it. With no source paths, select every world .puck source (one whose schema: is the world vocabulary's, or absent) and every .world.json under this directory recursively, in ordinal order. Each world document is written where its source sits relative to the tree with its compiled world (.puckb) beside it, every pipeline source they name ships compiled as a shader package in the store (packages/) at the output's root, a .world.json source ships as it stands with its compiled world unless the .puck source of its exact name emits that name, every other file of the tree (a package manifest, fonts, tunes, cartridges and their sources, pipeline sources) is copied to the same place, and every other *.world.json, *.puckb and stored package under --output is removed, so the output is the tree as a bootable package." };
        var checkOption = new Option<bool>(name: "--check") { Description = "With --tree, compile into a scratch directory and compare it with --output instead of writing there: exit 1 naming every file a fresh run writes that --output lacks or holds with other bytes, and every document, compiled world or stored package --output holds that the run does not write. Writes nothing under --output." };
        var writtenOption = new Option<string?>(name: "--written") { Description = "With --tree, write the files the run left under --output to this file once it succeeds, one output-relative path with forward slashes per line, and remove it before the run starts, so it exists only for a whole run." };

        var copyOption = new Option<string[]>(name: "--copy") { Description = "With --tree, copy only these folders (every file under one) and files of the tree beside the compiled documents, instead of every other file of the tree, and check document names for collisions only in these folders. A build that ships the packages one world reads names exactly those packages, plus the loose files they need.", };
        var entryOption = new Option<string[]>(name: "--entry") { Description = "With --tree, ship exactly the packages these world entries read, instead of every source and file of the tree: each entry (a package folder such as worlds/official, whose manifest names its world, or a world source or document inside one) is composed, every file the composition reads is recorded, and the sources among them are compiled and the packages they lie in copied whole, as `puck world player` ships a build. Repeatable, one shipment for the union. Takes no source paths and no --copy.", AllowMultipleArgumentsPerToken = true };
        var command = new Command(
            description: "Compile .puck source files into canonical JSON world or cartridge definitions, and each world document into its compiled world (.puckb) beside it.",
            name: "compile"
        ) {
            pathArgument,
            outputOption,
            strictOption,
            validateOption,
            measureOption,
            profileOption,
            budgetOption,
            ruleCalibrationOption,
            assetsOption,
            treeOption,
            writtenOption,
            checkOption,
            copyOption,
            entryOption,
        };

        command.Validators.Add(item: result => {
            if (result.GetValue(option: treeOption) is not null) {
                if ((result.GetValue(option: outputOption) is null) || result.GetValue(option: assetsOption)) {
                    result.AddError(errorMessage: "--tree requires --output (the mirrored tree's directory) and cannot be combined with --update-assets.");
                }
                if (result.GetValue(option: checkOption) && (result.GetValue(option: writtenOption) is not null)) {
                    result.AddError(errorMessage: "--check writes nothing, so it takes no --written report.");
                }
                if ((result.GetValue(option: entryOption) is { Length: > 0 }) && (((result.GetValue(argument: pathArgument)?.Length ?? 0) > 0) || (result.GetValue(option: copyOption) is { Length: > 0 }))) {
                    result.AddError(errorMessage: "--entry names what the run ships, so it takes no source paths and no --copy.");
                }
            } else if (result.GetValue(option: entryOption) is { Length: > 0 }) {
                result.AddError(errorMessage: "--entry names the packages a --tree run ships and requires --tree.");
            } else if (result.GetValue(option: copyOption) is { Length: > 0 }) {
                result.AddError(errorMessage: "--copy names the files a --tree run ships and requires --tree.");
            } else if (result.GetValue(option: checkOption)) {
                result.AddError(errorMessage: "--check compares a --tree run with its --output and requires --tree.");
            } else if (result.GetValue(option: writtenOption) is not null) {
                result.AddError(errorMessage: "--written reports a --tree run and requires --tree.");
            } else if ((result.GetValue(option: budgetOption) != 0) && !result.GetValue(option: validateOption)) {
                result.AddError(errorMessage: "--budget prices a validated world and requires --validate.");
            } else if ((result.GetValue(option: ruleCalibrationOption) is not null) && (result.GetValue(option: budgetOption) == 0)) {
                result.AddError(errorMessage: "--rule-calibration prices a sheet and requires --budget.");
            } else if ((result.GetValue(argument: pathArgument)?.Length ?? 0) == 0) {
                result.AddError(errorMessage: "At least one source path is required unless --tree is supplied.");
            } else if ((result.GetValue(argument: pathArgument)?.Length > 1) && (result.GetValue(option: outputOption) is not null)) {
                result.AddError(errorMessage: "--output requires exactly one source file.");
            }
        });
        command.SetAction(action: parseResult => {
            using var publication = WorldCompileSession.PublishKeptAtCommandEnd();
            using var measurement = parseResult.GetValue(measureOption) ? new CompilationMeasurement() : null;
            using var profiling = CompilationProfiling.Start(count: parseResult.GetValue(profileOption));
            var paths = (parseResult.GetValue(argument: pathArgument) ?? []);
            var copy = (parseResult.GetValue(option: copyOption) is { Length: > 0 } named ? named : null);

            if ((parseResult.GetValue(option: entryOption) is { Length: > 0 } entries) && (parseResult.GetValue(option: treeOption) is { } shippedTree)) {
                WorldShipment shipment;

                try {
                    shipment = WorldShipment.OfEntries(entries: entries, tree: Path.GetFullPath(path: shippedTree));
                } catch (InvalidDataException exception) {
                    return CliExit.Refuse(verb: "compile", what: "--entry", why: exception.Message);
                }

                Console.WriteLine(value: $"compile: the entries read {shipment.Packages.Count} package(s) ({string.Join(separator: ", ", values: shipment.Packages.Select(selector: static root => Path.GetFileName(path: root)))}) and {shipment.Files.Count} loose file(s); compiling {shipment.Sources.Count} source(s).");
                paths = [.. shipment.Sources];
                copy = [.. shipment.Copy];
            }

            if ((paths.Length == 0) && (parseResult.GetValue(option: treeOption) is { } sourceTree)) {
                paths = [.. TreeFiles(copy: copy, root: Path.GetFullPath(path: sourceTree)).Where(predicate: IsTreeSource)];
            }

            if ((parseResult.GetValue(option: treeOption) is { } checkedTree) && parseResult.GetValue(option: checkOption)) {
                return RunTreeCheck(
                    copy: copy,
                    output: parseResult.GetRequiredValue(option: outputOption)!,
                    paths: paths,
                    strict: parseResult.GetValue(option: strictOption),
                    tree: checkedTree,
                    validate: parseResult.GetValue(option: validateOption)
                );
            }

            if (parseResult.GetValue(option: treeOption) is { } tree) {
                return RunTree(
                    copy: copy,
                    output: parseResult.GetRequiredValue(option: outputOption)!,
                    paths: paths,
                    report: parseResult.GetValue(option: writtenOption),
                    strict: parseResult.GetValue(option: strictOption),
                    tree: tree,
                    validate: parseResult.GetValue(option: validateOption)
                );
            }

            Puck.State.Rules.RuleCostCalibration? ruleCalibration = null;

            if (parseResult.GetValue(option: ruleCalibrationOption) is { } calibrationPath) {
                try {
                    ruleCalibration = System.Text.Json.JsonSerializer.Deserialize(json: File.ReadAllText(path: calibrationPath), jsonTypeInfo: Puck.World.WorldJsonContext.Default.For<Puck.State.Rules.RuleCostCalibration>());
                } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) {
                    return CliExit.Refuse(verb: "compile", what: calibrationPath, why: $"is not a rule cost calibration: {error.Message}");
                }
                if ((ruleCalibration?.Refusal() ?? (ruleCalibration is null ? "holds no calibration" : null)) is { } refusal) {
                    return CliExit.Refuse(verb: "compile", what: calibrationPath, why: refusal);
                }
            }

            foreach (var path in paths) {
                var exitCode = Run(
                    output: parseResult.GetValue(option: outputOption),
                    path: path,
                    strict: parseResult.GetValue(option: strictOption),
                    validate: parseResult.GetValue(option: validateOption),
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
