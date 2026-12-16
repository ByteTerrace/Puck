using Puck.Cli.Format;
using Puck.Cli.Source;
using Puck.World.Machines;
using Puck.Transpiler.Diagnostics;
using Puck.World.Transpiler.Validation;
using System.CommandLine;
using System.Text.Json.Nodes;

namespace Puck.Cli.Transpiler;

/// <summary><c>puck lint</c> — the one "check my sources, write nothing" verb: reports everything the editor shows for a
/// <c>.puck</c> source (<see cref="WorldSourceDiagnostics"/>: the compile, the linter's rules, the composed world's
/// validation and the reference lint) and everything <c>puck compile --validate</c> adds for a root a World starts
/// (<see cref="WorldReachChecks"/>: its tests' expectations and every document its references reach), then, over a
/// directory, the library declarations no source of it reads.</summary>
public static class LintCommand {
    private const string Verb = "lint";

    // A finding placed in another file (an import's declaration, a basis's row) is that file's, so a directory lint
    // prints it once, under the first source that composes it, however many sources compose that file.
    private static string ReportedKey(Diagnostic diagnostic) => string.Join(
        separator: '\n',
        diagnostic.Code,
        diagnostic.Severity,
        Puck.Abstractions.PuckPaths.Normalize(path: diagnostic.SourcePath!),
        diagnostic.Span.Offset,
        diagnostic.Message
    );
    // Whether findings fail the run: an error always, a warning under --strict.
    private static bool Fails(DiagnosticBag diagnostics, bool strict) => (diagnostics.HasErrors || (strict && diagnostics.HasWarnings));
    // Prints one source's findings: the report an editor would show, or one JSON object per finding.
    private static void Report(DiagnosticBag diagnostics, string filePath, string sourceText, CliJsonLines? records) {
        if (diagnostics.Count == 0) { return; }
        if (records is null) {
            Console.WriteLine(value: diagnostics.FormatReport(filePath: filePath, sourceText: sourceText));
            return;
        }
        foreach (var diagnostic in diagnostics) {
            records.Write(record: new JsonObject {
                ["path"] = CliPaths.ToDisplay(fullPath: Path.GetFullPath(path: (diagnostic.SourcePath ?? filePath))),
                ["line"] = diagnostic.Span.Line,
                ["column"] = diagnostic.Span.Column,
                ["severity"] = diagnostic.Severity switch {
                    DiagnosticSeverity.Error => "error",
                    DiagnosticSeverity.Warning => "warning",
                    _ => "info",
                },
                ["code"] = diagnostic.Code,
                ["message"] = diagnostic.Message,
            });
        }
    }
    private static int LintFile(string filePath, bool strict, WorldMachineCatalog machines, string catalogFingerprint, CliJsonLines? records, HashSet<string>? reported = null, PuckLibraryUse? libraries = null) {
        string sourceText;

        try {
            sourceText = File.ReadAllText(path: filePath);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: filePath), why: ex.Message);
        }

        var diagnostics = WorldSourceDiagnostics.Diagnose(
            catalogFingerprint: catalogFingerprint,
            foreign: Puck.GamingBricks.Transpiler.CartridgeLanguageServices.Diagnose,
            libraries: libraries,
            machines: machines,
            reach: new WorldReachChecks(Held: CompileCommand.HeldWorlds(sourcePath: filePath), HeldBy: CompileCommand.HeldWorldsList),
            source: sourceText,
            sourcePath: filePath,
            vocabularies: CliVocabularyResolver.Instance
        );

        if (reported is not null) {
            _ = diagnostics.RemoveAll(match: diagnostic => ((diagnostic.SourcePath is not null) && !reported.Add(item: ReportedKey(diagnostic: diagnostic))));
        }
        Report(diagnostics: diagnostics, filePath: filePath, records: records, sourceText: sourceText);

        return (Fails(diagnostics: diagnostics, strict: strict) ? CliExit.Failed : CliExit.Success);
    }

    public static Command Create() {
        var pathArgument = new Argument<string>(name: "path") {
            Description = "The .puck file or directory to lint.",
        };
        var strictOption = new Option<bool>(name: "--strict") {
            Description = "Treat warnings as errors (exit code 1).",
        };
        var jsonOption = CliOptions.Json(description: "Write one JSON object per finding (path, line, column, severity, code, message) instead of the report.");
        var command = new Command(
            description: "Report everything the editor and compile --validate flag in .puck sources, writing nothing.",
            name: Verb
        ) {
            pathArgument,
            strictOption,
            jsonOption,
        };

        command.Detail(detail: """
            Each source is diagnosed as the language server diagnoses it (the compile, the linter's rules, the composed
            world's validation and the reference lint) and, for a root a World starts, as compile --validate validates
            it: its test blocks' expectations compiled over the composed world, and every document its references reach
            admitted as a running World admits it (build/HeldWorlds.txt names documents a reference may not reach). A
            directory is walked as puck search walks it, leaving out build output, agent worktrees and the read-only
            experimental/ tree below it, and adds the library declarations no source of it reads. A finding another
            file owns prints once, under the first source that composes it.

            Exit codes: 0 no finding fails; 1 an error, or a warning under --strict; 2 a path that does not exist, is
            not a .puck source, holds none, or a source that cannot be read.
            """);
        command.SetAction(action: parseResult => Execute(
            json: parseResult.GetValue(option: jsonOption),
            path: parseResult.GetValue(argument: pathArgument)!,
            strict: parseResult.GetValue(option: strictOption)
        ));

        return command;
    }
    /// <summary>Lints a <c>.puck</c> file, or every <c>.puck</c> source under a directory.</summary>
    /// <param name="path">The file or directory.</param>
    /// <param name="strict">Whether a warning fails the run.</param>
    /// <param name="json">Whether to write one JSON object per finding (<see cref="CliJsonLines"/>).</param>
    /// <returns>0 no finding fails; 1 an error, or a warning under <paramref name="strict"/>; 2 a refusal, which no
    /// finding elsewhere in the run hides.</returns>
    public static int Execute(string path, bool strict, bool json = false) {
        var fullPath = Path.GetFullPath(path: path);

        if (File.Exists(path: fullPath) && !string.Equals(a: Path.GetExtension(path: fullPath), b: ".puck", comparisonType: StringComparison.OrdinalIgnoreCase)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: fullPath), why: "is not a .puck source.");
        }
        if (!File.Exists(path: fullPath) && !Directory.Exists(path: fullPath)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: fullPath), why: "does not exist.");
        }

        var machines = CliWorldVocabulary.EnsureInstalled();
        var catalogFingerprint = CliWorldVocabulary.Fingerprint(catalog: machines);

        using var records = CliJsonLines.Open(json: json);

        if (File.Exists(path: fullPath)) {
            return LintFile(catalogFingerprint: catalogFingerprint, filePath: fullPath, machines: machines, records: records, strict: strict);
        }
        if (FileWalk.Enumerate(exclude: FileWalk.Quarantine, extension: ".puck", include: [], roots: [fullPath], verb: Verb) is not { } files) {
            return CliExit.Refused;
        }
        if (files.Count == 0) {
            return CliExit.Empty(verb: Verb, selection: CliPaths.ToDisplay(fullPath: fullPath), why: "holds no .puck source");
        }

        var failed = false;
        var refused = false;
        var reported = new HashSet<string>(comparer: StringComparer.Ordinal);
        var libraries = new PuckLibraryUse();

        foreach (var file in files) {
            switch (LintFile(catalogFingerprint: catalogFingerprint, filePath: file, libraries: libraries, machines: machines, records: records, reported: reported, strict: strict)) {
                case CliExit.Failed:
                    failed = true;
                    break;
                case CliExit.Refused:
                    refused = true;
                    break;
            }
        }
        // A library declaration is for its importers, so whether one is read is known only once every source of the
        // directory has been read; its findings are judged as every other finding is.
        foreach (var library in libraries.Unused().GroupBy(keySelector: static finding => finding.SourcePath!, comparer: StringComparer.Ordinal)) {
            var unused = new DiagnosticBag();

            foreach (var finding in library) {
                unused.Report(diagnostic: finding);
            }
            Report(diagnostics: unused, filePath: library.Key, records: records, sourceText: File.ReadAllText(path: library.Key));
            failed |= Fails(diagnostics: unused, strict: strict);
        }

        return (refused ? CliExit.Refused : (failed ? CliExit.Failed : CliExit.Success));
    }
}
