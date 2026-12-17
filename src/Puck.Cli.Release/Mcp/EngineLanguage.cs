using Puck.Mcp;

namespace Puck.Cli.Mcp;

/// <summary>Only engine workers load the checkout's language services.</summary>
public static class EngineLanguage {
    public static OperatorLanguage Create(string checkout) => new(
        Check: (source, validate) => CheckSource(checkout: checkout, source: source, validate: validate),
        Search: (query, limit) => SearchLibrary(checkout: checkout, limit: limit, query: query),
        Test: request => RunTest(checkout: checkout, request: request)
    );

    // The standard library's declarations, indexed once per change to its sources: the newest write time and the file
    // count stand for the tree, so an edit, an added file or a deleted one indexes it again.
    private static (DateTime Newest, int Files, IReadOnlyList<Puck.Transpiler.Modules.DocumentDeclaration> Declarations, IReadOnlyList<string> Unparsed)? HeldLibrary;
    private static readonly Lock LibraryGate = new();

    // One puck_library search over the checkout's standard library.
    private static OperatorLibraryAnswer SearchLibrary(string checkout, string query, int limit) {
        var directory = Path.Combine(path1: checkout, path2: "worlds", path3: "standard");
        var files = new DirectoryInfo(path: directory).EnumerateFiles(searchPattern: "*.puck", searchOption: SearchOption.AllDirectories).ToArray();
        var newest = ((files.Length == 0) ? DateTime.MinValue : files.Max(selector: static file => file.LastWriteTimeUtc));
        IReadOnlyList<Puck.Transpiler.Modules.DocumentDeclaration> declarations;
        IReadOnlyList<string> unparsed;

        lock (LibraryGate) {
            if ((HeldLibrary is not { } held) || (held.Newest != newest) || (held.Files != files.Length)) {
                var (indexed, failed) = (Puck.Cli.Library.LibraryCommand.Index(directory: directory) ?? ([], [directory]));

                HeldLibrary = (newest, files.Length, indexed, failed);
            }
            (declarations, unparsed) = (HeldLibrary.Value.Declarations, HeldLibrary.Value.Unparsed);
        }
        var terms = query.Split(separator: ' ', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        return new OperatorLibraryAnswer(
            Matches: [.. Puck.Transpiler.Modules.DocumentDeclarations.Search(declarations: declarations, limit: limit, terms: terms).Select(selector: static match => new OperatorLibraryMatch(
                Kind: match.Kind, Line: match.Span.Line, Path: match.Path, Signature: match.Signature, Summary: match.Summary))],
            Searched: declarations.Count,
            Unparsed: [.. unparsed.Select(selector: static path => Puck.Abstractions.PuckPaths.Slashed(path: path))]
        );
    }
    // One puck_test run: the request's test worlds, inside the adapter's checkout, run by the verb in fresh workers as the
    // CLI runs them, with what the verb printed captured for this call alone.
    private static OperatorTestAnswer RunTest(string checkout, OperatorTestRequest request) {
        var root = Path.GetFullPath(path: checkout);
        var path = Path.GetFullPath(path: (Path.IsPathFullyQualified(path: request.Source) ? request.Source : Path.Combine(path1: root, path2: request.Source)));
        var slashed = Puck.Abstractions.PuckPaths.Slashed(path: path);

        if (!File.Exists(path: path) && !Directory.Exists(path: path)) {
            return new OperatorTestAnswer(ExitCode: 2, Refusal: $"no test world or directory at {slashed}", Transcript: string.Empty);
        }
        // The verb builds the World of the checkout it runs in, so a test world in another checkout (a worktree nested
        // under this one included) would run against code that is not its own.
        var owner = RepositoryPaths.FindRootAbove(start: (Directory.Exists(path: path) ? path : Path.GetDirectoryName(path: path)!));

        if ((owner is null) || !Puck.Abstractions.PuckPaths.Comparer.Equals(x: Path.GetFullPath(path: owner), y: root) ||
            !CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repository) ||
            !Puck.Abstractions.PuckPaths.Comparer.Equals(x: Path.GetFullPath(path: repository), y: root)) {
            return new OperatorTestAnswer(ExitCode: 2, Refusal: $"{slashed} is outside the adapter's checkout {Puck.Abstractions.PuckPaths.Slashed(path: root)}; another worktree runs its tests with its own CLI (puck test)", Transcript: string.Empty);
        }
        var transcript = new StringWriter();
        int exit;

        var captured = TextWriter.Synchronized(writer: transcript);

        using (CliConsole.Bind(error: captured, output: captured)) {
            try {
                exit = Puck.Cli.Test.TestCommand.Run(filters: request.Filters, jobs: request.Jobs, paths: [path], reproduce: request.Reproduce);
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)) {
                Console.Error.WriteLine(value: $"ERROR: {exception.Message}");
                exit = 2;
            }
        }
        return new OperatorTestAnswer(ExitCode: exit, Refusal: null, Transcript: transcript.ToString());
    }

    // One puck_compile check: the source resolved against the adapter's checkout, compiled and validated as
    // every `puck compile` does, its findings located for the caller.
    private static OperatorCompileAnswer CheckSource(string checkout, string source, bool validate) {
        var path = Path.GetFullPath(path: (Path.IsPathFullyQualified(path: source) ? source : Path.Combine(path1: checkout, path2: source)));

        if (!File.Exists(path: path)) {
            return new OperatorCompileAnswer(Diagnostics: [], Documents: [], EvaluationWork: 0, Refusal: $"no source at {Puck.Abstractions.PuckPaths.Slashed(path: path)}", Success: false);
        }

        var check = Puck.Cli.Transpiler.CompileCommand.CheckWorldSource(sourcePath: path, validate: validate);

        return new OperatorCompileAnswer(
            Diagnostics: [.. check.Diagnostics.Select(selector: finding => new OperatorDiagnostic(
                Code: finding.Code,
                Column: finding.Span.Column,
                Line: finding.Span.Line,
                Message: finding.Message,
                Path: Puck.Abstractions.PuckPaths.Slashed(path: (finding.SourcePath ?? path)),
                Severity: finding.Severity switch {
                    Puck.Transpiler.Diagnostics.DiagnosticSeverity.Error => "error",
                    Puck.Transpiler.Diagnostics.DiagnosticSeverity.Warning => "warning",
                    _ => "info",
                }
            ))],
            Documents: check.Documents,
            EvaluationWork: check.EvaluationWork,
            Refusal: check.Refusal,
            Success: check.Success
        );
    }
}
