using Puck.Confinement;
using Puck.Abstractions;
using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using Puck.Transpiler.Diagnostics;
using Puck.World.Transpiler;
using Puck.World.Transpiler.Composition;
using Puck.World.Transpiler.Validation;
using Puck.World;

namespace Puck.Cli.Transpiler;

public static partial class CompileCommand {
    /// <summary>The repository-relative path of the held-worlds list: the world documents a checkout holds out of every
    /// validation but their own, one repository-relative source path per line with <c>#</c> starting a comment. A
    /// validated root whose references reach one is refused, naming the reference
    /// (<see cref="WorldSemanticValidator.ValidateReachedDocuments"/>).</summary>
    public const string HeldWorldsList = "build/HeldWorlds.txt";

    // The documents the checkout holding `sourcePath` holds out of validation, as full paths: none outside a checkout, or
    // in one without the list.
    private static IReadOnlyCollection<string> HeldWorlds(string sourcePath) {
        if (RepositoryPaths.FindRootAbove(start: (Path.GetDirectoryName(path: Path.GetFullPath(path: sourcePath)) ?? sourcePath)) is not { } root) {
            return [];
        }
        var list = Path.Combine(path1: root, path2: HeldWorldsList);

        return (File.Exists(path: list)
            ? [.. CliText.PathList(text: File.ReadAllText(path: list)).Select(selector: entry => Path.GetFullPath(path: Path.Combine(path1: root, path2: entry)))]
            : []);
    }
    // The rule price sheet of a composed, validated world, as `world.budget.rules` reads it from a running one: the tick's
    // total against the ceiling, the share of each module instance (a line's name before its generated joiner) and of
    // the world's own lines, then the costliest `lines` lines.
    // A calibration given on the command line stands in for every device's own figures, or for a device of its own in a
    // world that authors none.
    private static void PrintRuleBudget(System.Text.Json.Nodes.JsonObject composed, int lines, string name, Puck.State.Rules.RuleCostCalibration? calibration) {
        if (!WorldDefinitionFileSource.TryReadDocument(definition: out var definition, json: composed.ToJsonString(), reason: out var reason, refusal: out _, sourceName: name) || (definition is null)) {
            Console.Error.WriteLine(value: $"budget: '{name}' could not be read for pricing: {reason}");
            return;
        }
        if (calibration is not null) {
            var render = definition.Render;
            var devices = ((render.Devices is { Count: > 0 } authored)
                ? authored.Select(selector: device => device with { Rules = calibration }).ToArray()
                : [new WorldDeviceProfile(Match: string.Empty, Name: "calibrated", Quality: Puck.Abstractions.Presentation.QualityTier.High, Rules: calibration)]);

            definition = definition with { RenderRaw = render with { Devices = devices } };
        }

        WorldRuleCompilation compilation;

        try {
            compilation = WorldRuleCompilation.Compile(definition: definition);
        } catch (Puck.State.RuleException exception) {
            Console.Error.WriteLine(value: $"budget: '{name}' has a rule that does not compile, so it has no sheet: {exception.Message}");
            return;
        }
        var contributors = compilation.WorkContributors;
        var arena = WorldSlotLanes.Seeded(definition: definition);

        Console.WriteLine(value: $"budget '{name}': {compilation.WorkBudget.WorkUnitsPerTick} work units a tick, {contributors.Count} lines");
        Console.WriteLine(value: $"  state: {definition.StateCatalog.Rows.Count} rows, {arena.Bytes} arena bytes at boot");
        foreach (var line in compilation.Pricing.Describe(prefix: "  rules")) {
            Console.WriteLine(value: line);
        }
        foreach (var share in contributors
            .GroupBy(keySelector: static line => (line.Name.Contains(value: Puck.State.GeneratedName.Joiner) ? line.Name[..line.Name.IndexOf(value: Puck.State.GeneratedName.Joiner)] : "(world)"), comparer: StringComparer.Ordinal)
            .Select(selector: static group => (Owner: group.Key, Units: group.Sum(selector: static line => (line.WorkUnits.IsKnown ? line.WorkUnits.Units : 0L)), Lines: group.Count()))
            .OrderByDescending(keySelector: static share => share.Units)
            .ThenBy(keySelector: static share => share.Owner, comparer: StringComparer.Ordinal)) {
            Console.WriteLine(value: $"  {share.Owner}: {share.Units} over {share.Lines} lines");
        }
        // Costliest first in time on the device admission holds to the budget, which is the order a refusal names.
        var slowest = compilation.Pricing.Slowest;
        var timed = contributors
            .Select(selector: line => (Line: line, Time: slowest.Calibration.Time(line: line)))
            .OrderByDescending(keySelector: static entry => entry.Time.WorkUnits, comparer: Comparer<RuleWork>.Create(comparison: RuleWork.Compare))
            .ThenBy(keySelector: static entry => entry.Line.Name, comparer: StringComparer.Ordinal);

        foreach (var (line, time) in timed.Take(count: lines)) {
            var milliseconds = (time.WorkUnits.IsKnown ? Puck.State.Rules.RuleTime.Milliseconds(picoseconds: time.WorkUnits.Units) : time.WorkUnits.ToString());

            Console.WriteLine(value: $"  {milliseconds,10} {line.WorkUnits,10} {line.Name} x{line.Multiplier} check {line.CheckUnits} fire {line.FiringUnits}: {line.Response}");
        }
        // Each line's answer to the changes one tick can bring (one at every member of a family it sweeps, at every body
        // that moves), costliest first: the dearest is the realistic tick's second part, so these name what bounds a world
        // of many stations or bodies, where the list above names what one change costs.
        var answers = contributors
            .Select(selector: line => (Line: line, Answer: slowest.Calibration.Answer(line: line)))
            .Where(predicate: static entry => (RuleWork.Compare(left: entry.Answer, right: RuleWork.Zero) > 0))
            .OrderByDescending(keySelector: static entry => entry.Answer, comparer: Comparer<RuleWork>.Create(comparison: RuleWork.Compare))
            .ThenBy(keySelector: static entry => entry.Line.Name, comparer: StringComparer.Ordinal)
            .ToArray();

        Console.WriteLine(value: $"  answers to one tick's changes on '{slowest.Device}': {answers.Length} lines");
        foreach (var (line, answer) in answers.Take(count: lines)) {
            var milliseconds = (answer.IsKnown ? Puck.State.Rules.RuleTime.Milliseconds(picoseconds: answer.Units) : answer.ToString());

            Console.WriteLine(value: $"  {milliseconds,10} {line.Name} x{line.Multiplier} changes {line.IndependentChanges}");
        }
        // What recurs on every tick of play, costliest first, so the realistic tick's first part names its lines as its
        // dearest change does; summed here before the exclusion tree discounts exclusive firings.
        var recurring = contributors
            .Select(selector: line => slowest.Calibration.Recurring(line: line))
            .Where(predicate: static line => (RuleWork.Compare(left: line.WorkUnits, right: RuleWork.Zero) > 0))
            .OrderByDescending(keySelector: static line => line.WorkUnits, comparer: Comparer<RuleWork>.Create(comparison: RuleWork.Compare))
            .ThenBy(keySelector: static line => line.Name, comparer: StringComparer.Ordinal)
            .ToArray();

        Console.WriteLine(value: $"  recurring on '{slowest.Device}': {recurring.Length} lines");
        foreach (var line in recurring.Take(count: lines)) {
            var milliseconds = (line.WorkUnits.IsKnown ? Puck.State.Rules.RuleTime.Milliseconds(picoseconds: line.WorkUnits.Units) : line.WorkUnits.ToString());

            Console.WriteLine(value: $"  {milliseconds,10} {line.Name} x{line.Multiplier} judged {line.RecurringJudged} fired {line.RecurringFirings}");
        }
    }

    // The typed document model's serializer metadata, configured once per process on a background thread from the first
    // world compile on. Configuring it compiles thousands of generated metadata methods and the serializer's generic
    // instantiations over every value type in the graph, which this unprecompiled CLI does on first use, about a third of
    // a lab's validated compile; begun here, it runs while the root lowers and composes rather than when validation
    // first reads the composed document.
    private static readonly Lazy<Thread> DocumentMetadata = new(valueFactory: WorldJsonContext.StartPreparing);

    /// <summary>Compiles and, when asked, validates one world source through the process's one compile session, as
    /// <c>puck compile --validate</c> does, without writing anything: the check the local Operator's <c>puck_compile</c>
    /// runs, whose session stays warm for the adapter's life.</summary>
    /// <param name="sourcePath">The world source's full path.</param>
    /// <param name="validate">Whether each root the source emits is composed and validated, as <c>--validate</c> does.</param>
    /// <returns>The check: its acknowledged diagnostics, the document names it emits, its evaluation work and the
    /// source text the diagnostics' spans index; or a refusal for a source this check does not read.</returns>
    public static WorldSourceCheck CheckWorldSource(string sourcePath, bool validate) {
        string source;

        try {
            source = File.ReadAllText(path: sourcePath);
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) {
            return new WorldSourceCheck(Diagnostics: [], Documents: [], EvaluationWork: 0, Refusal: $"could not read '{CliPaths.ToDisplay(fullPath: sourcePath)}': {error.Message}", Source: string.Empty, Success: false);
        }
        if (ReferenceEquals(objA: Puck.Cli.Format.CliVocabularyResolver.Instance.Resolve(source: source), objB: Puck.GamingBricks.Transpiler.CartridgeVocabulary.Instance)) {
            return new WorldSourceCheck(Diagnostics: [], Documents: [], EvaluationWork: 0, Refusal: "a cartridge source is compiled by `puck compile`, which writes its document; this check reads world sources.", Source: source, Success: false);
        }

        var (compilation, diagnostics, outputs, _) = CompileWorld(budgetLines: 0, imports: ImportHandling.Validate, ruleCalibration: null, source: source, sourcePath: sourcePath, updateAssets: false, validate: validate);

        return new WorldSourceCheck(
            Diagnostics: [.. diagnostics],
            Documents: [.. outputs.Select(selector: static output => output.Name)],
            EvaluationWork: compilation.EvaluationWork,
            Refusal: null,
            Source: source,
            Success: (compilation.Success && !diagnostics.HasErrors)
        );
    }

    private static int ExecuteWorldCompilation(string source, string sourcePath, string? outputPath, ImportHandling imports, bool strict, bool validate, bool updateAssets, IDictionary<string, string>? written = null, int budgetLines = 0, Puck.State.Rules.RuleCostCalibration? ruleCalibration = null) {
        var (compilation, diagnostics, outputs, sourceCompilation) = CompileWorld(budgetLines: budgetLines, imports: imports, ruleCalibration: ruleCalibration, source: source, sourcePath: sourcePath, updateAssets: updateAssets, validate: validate);

        PrintDiagnostics(diagnostics: diagnostics, filePath: sourcePath, sourceText: source);
        if (diagnostics.HasErrors || (strict && diagnostics.HasWarnings) || !compilation.Success) { return 1; }
        return WriteWorldOutputs(compilation: compilation, diagnostics: diagnostics, outputPath: outputPath, outputs: outputs, source: source, sourceCompilation: sourceCompilation, sourcePath: sourcePath, validate: validate, written: written);
    }
    // The compile and the validation a world source's every check shares, with acknowledged warnings removed; nothing is
    // printed or written.
    private static (WorldCompilation Compilation, DiagnosticBag Diagnostics, WorldOutput[] Outputs, WorldCompiledSource? SourceCompilation) CompileWorld(string source, string sourcePath, ImportHandling imports, bool validate, bool updateAssets, int budgetLines, Puck.State.Rules.RuleCostCalibration? ruleCalibration) {
        _ = DocumentMetadata.Value;

        // A compile whose every input is unchanged since the last is served whole; refreshing an asset lock reads the
        // assets afresh, so it compiles.
        var compilation = (updateAssets
            ? WorldCompileSession.Shared.Compile(source, sourcePath: sourcePath, imports: imports, allowMultiple: true, updateAssets: true)
            : WorldCompileSession.Shared.CompileHeld(allowMultiple: true, imports: imports, source: source, sourcePath: sourcePath));
        var diagnostics = compilation.Diagnostics;

        CompilationMeasurement.Note(done: (compilation.EvaluationWork - compilation.KeptWork), path: sourcePath, work: compilation.EvaluationWork);

        var sourceCompilation = (compilation.Success ? WorldCompiledSource.From(compilation: compilation) : null);
        // One output per document name the source emits (WorldCompilation.DocumentNames): each world a composition
        // declares, or the one document an ordinary source lowers to, under its stem. A module library emits none.
        var outputs = compilation.DocumentNames(sourcePath: sourcePath).Select(selector: name => (compilation.Worlds.FirstOrDefault(predicate: world => string.Equals(a: world.Name, b: name, comparisonType: StringComparison.Ordinal))
            ?? new WorldOutput(name, compilation.Json!, compilation.SourceMap, compilation.TestWorlds))).ToArray();

        if ((validate || updateAssets) && !diagnostics.HasErrors) {
            var machines = CliWorldVocabulary.EnsureInstalled();
            var fingerprint = CliWorldVocabulary.Fingerprint(catalog: machines);

            foreach (var output in outputs) {
                if (WorldSemanticValidator.IsRootDocument(loweredJson: output.Json)) {
                    var validated = WorldSemanticValidator.ValidateComposedWorld(output.Json, output.SourceMap, diagnostics, sourcePath, machines, fingerprint, sourceCompilation: sourceCompilation);

                    // A test world's expectations compile at its install; compiling them here refuses offline what
                    // that install would.
                    if (validate && (validated is not null) && !diagnostics.HasErrors) {
                        WorldSemanticValidator.ValidateTestRules(composedRoot: validated, diagnostics: diagnostics, loweredRoot: output.Json, tests: output.TestWorlds);
                        // What the root's portals, screens, sky layers, adjacencies and followed rows start, it admits
                        // at run time; a destination that would refuse is refused here instead, as is one the checkout
                        // holds out of validation.
                        WorldSemanticValidator.ValidateReachedDocuments(catalogFingerprint: fingerprint, composedRoot: validated, diagnostics: diagnostics, known: outputs.Select(selector: static named => named.Name),
                            machines: machines, sourceMap: output.SourceMap, sourcePath: sourcePath, held: HeldWorlds(sourcePath: sourcePath), heldBy: HeldWorldsList);
                    }

                    // A world refused for its work alone is the one whose sheet matters most, so a composed world is priced
                    // whatever its validation found.
                    if ((budgetLines > 0) && (validated is not null)) {
                        PrintRuleBudget(calibration: ruleCalibration, composed: validated, lines: budgetLines, name: output.Name);
                    }
                }
            }
        }
        compilation.Acknowledgements.Acknowledge(diagnostics: diagnostics);
        return (compilation, diagnostics, outputs, sourceCompilation);
    }
    // Writes what a checked world source emits, as `puck compile` does once its check passes.
    private static int WriteWorldOutputs(WorldCompilation compilation, DiagnosticBag diagnostics, WorldOutput[] outputs, string source, WorldCompiledSource? sourceCompilation, string sourcePath, string? outputPath, bool validate, IDictionary<string, string>? written) {
        // A module library declares no world and lowers to an empty document, so it has no document to write; the
        // sources that import it carry what it defines. This is the design, not a notable outcome, so a tree build
        // compiling every module fragment beside its worlds prints nothing for it.
        if (outputs.Length == 0) {
            return 0;
        }

        // A world source has no committed document, so a validation writes nothing into the source tree: only an
        // explicit --output (or a tree run's) receives the documents it proved.
        if (validate && (outputPath is null) && (written is null)) {
            if (compilation.Assets?.SaveUpdatedLock(diagnostics: diagnostics) == false) {
                PrintDiagnostics(diagnostics: diagnostics, filePath: sourcePath, sourceText: source);
                return 1;
            }
            Console.WriteLine(value: $"Validated '{Path.GetFileName(path: sourcePath)}' ({string.Join(separator: ", ", values: outputs.Select(selector: static output => output.Name))}); nothing written without --output.");
            return 0;
        }

        // Each document lands under the name it is emitted by, in one directory: beside the source, where a mirrored
        // tree writes the source's own directory, or in the directory a composition's -o names. Only an ordinary
        // source's -o outside a tree run names its document's file itself. Declared names are validated as portable
        // filename stems.
        var composed = (compilation.Worlds.Count > 0);
        var named = (!composed && (written is null) && (outputPath is not null));
        var directory = ((written is not null)
            ? Path.GetDirectoryName(path: outputPath!)!
            : (composed
                ? (outputPath ?? Path.GetDirectoryName(path: sourcePath)!)
                : Path.GetDirectoryName(path: (outputPath ?? sourcePath))!)
        );

        // A document name is unique ignoring case, so no two outputs of one run may land on one document file: two
        // worlds of this source, or a world of this source and one an earlier source of the same tree run wrote. Both
        // are two files carrying one document name, refused in the words every door refuses that in.
        var destinations = outputs.Select(selector: output => Path.GetFullPath(path: (named ? outputPath! : Path.Combine(path1: directory, path2: WorldDocumentName.DocumentFile(name: output.Name))))).ToArray();
        // Each destination held so far, spelled as it was claimed, and the source that claimed it.
        var claimed = new Dictionary<string, (string Destination, string Owner)>(comparer: DocumentName.Comparer);

        foreach (var (key, owner) in (written ?? new Dictionary<string, string>())) {
            claimed[key] = (key, owner);
        }
        foreach (var destination in destinations) {
            if (claimed.TryGetValue(key: destination, value: out var held)) {
                var collision = DocumentName.Collision(
                    heldFile: PuckPaths.Normalize(path: held.Owner),
                    heldName: WorldDocumentName.OfDocumentFile(path: Path.GetFileName(path: held.Destination)),
                    otherFile: PuckPaths.Normalize(path: sourcePath),
                    otherName: WorldDocumentName.OfDocumentFile(path: Path.GetFileName(path: destination))
                );

                Console.Error.WriteLine(value: $"error: {collision} Nothing from '{Path.GetFileName(path: sourcePath)}' was written.");
                return 1;
            }
            claimed.Add(key: destination, value: (destination, sourcePath));
        }
        var staged = new List<(AtomicFile.PendingWrite Write, string Destination)>();
        var documents = new byte[destinations.Length][];
        // Each compiled world composes where its source sits, so it reads the document as the source wrote it.
        var composedDocuments = outputs.Select(selector: static output => CanonicalJsonDocument.Serialize(node: output.Json)).ToArray();
        var sourceDirectory = Path.GetDirectoryName(path: Path.GetFullPath(path: sourcePath))!;

        // A document written away from its source names every file it references from where it lands; a mirrored tree
        // keeps the source's layout, so its documents land where their paths already hold.
        if ((written is null) && !PuckPaths.Comparer.Equals(x: Path.GetFullPath(path: directory), y: sourceDirectory)) {
            var machines = CliWorldVocabulary.EnsureInstalled();

            for (var index = 0; (index < destinations.Length); index++) {
                var authored = Path.Combine(path1: sourceDirectory, path2: WorldDocumentName.DocumentFile(name: outputs[index].Name));

                WorldDocumentPaths.RelocateDocumentFields(module: outputs[index].Json, sourceDocumentPath: authored, targetDocumentPath: destinations[index]);
                if (!WorldModuleNamespace.TryRelocateConfigurationAssets(
                    catalog: machines,
                    module: outputs[index].Json,
                    reason: out var reason,
                    sourceDocumentPath: authored,
                    targetDocumentPath: destinations[index]
                )) {
                    Console.Error.WriteLine(value: $"error: '{outputs[index].Name}' cannot be written away from its source: {reason}");
                    return 1;
                }
            }
        }

        try {
            for (var index = 0; (index < destinations.Length); index++) {
                var destination = destinations[index];

                documents[index] = CanonicalJsonDocument.Serialize(node: outputs[index].Json);
                staged.Add(item: (AtomicFile.StageAllBytes(path: destination, bytes: documents[index]), destination));
            }
            if (compilation.Assets?.SaveUpdatedLock(diagnostics: diagnostics) == false) {
                PrintDiagnostics(diagnostics: diagnostics, filePath: sourcePath, sourceText: source);
                return 1;
            }
            foreach (var (pending, destination) in staged) {
                pending.Commit();
                written?.Add(
                    key: destination,
                    value: sourcePath
                );
            }
            // Each document's compiled world sits beside it, composed where its source sits, as a boot of the source
            // composes it. A source is reported compiled only once its world step has not refused it.
            for (var index = 0; (index < destinations.Length); index++) {
                var exitCode = WriteCompiledWorld(
                    besidePath: destinations[index],
                    composeAt: Path.Combine(
                        path1: Path.GetDirectoryName(path: sourcePath)!,
                        path2: WorldDocumentName.DocumentFile(name: outputs[index].Name)
                    ),
                    document: composedDocuments[index],
                    sourceCompilation: sourceCompilation,
                    written: written
                );

                if (exitCode != 0) {
                    return exitCode;
                }
                Console.WriteLine(value: $"Successfully compiled '{Path.GetFileName(path: sourcePath)}' -> '{CliPaths.ToDisplay(fullPath: destinations[index])}'.");
            }
            return 0;
        } catch (IOException error) {
            Console.Error.WriteLine(value: $"error: Could not publish compiled worlds: {error.Message}");
            return 2;
        } catch (UnauthorizedAccessException error) {
            Console.Error.WriteLine(value: $"error: Could not publish compiled worlds: {error.Message}");
            return 2;
        } finally {
            foreach (var (pending, _) in staged) {
                pending.Dispose();
            }
        }
    }
}
/// <summary>What <see cref="CompileCommand.CheckWorldSource"/> found for one world source.</summary>
/// <param name="Success">Whether the source compiled and every root it emits validated with no error.</param>
/// <param name="Diagnostics">The findings, acknowledged warnings removed.</param>
/// <param name="Documents">The document names the source emits; none for a module library.</param>
/// <param name="EvaluationWork">The compile's evaluation work, in the budget's units.</param>
/// <param name="Source">The source text the diagnostics' spans index.</param>
/// <param name="Refusal">Why the source was not checked at all, or <see langword="null"/> when it was.</param>
public sealed record WorldSourceCheck(bool Success, IReadOnlyList<Puck.Transpiler.Diagnostics.Diagnostic> Diagnostics, IReadOnlyList<string> Documents, long EvaluationWork, string Source, string? Refusal);
