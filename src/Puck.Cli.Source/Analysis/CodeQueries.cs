using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>
/// The one way to ask about the checkout's C# code, for a verb and for any other caller. A question goes to the checkout's
/// service, which starts when there is none; without one the same code answers it here. Both give the same answer for the
/// same state of the sources, and the answer names that state.
/// </summary>
public static class CodeQueries {
    /// <summary>Asks one question.</summary>
    /// <param name="query">The question.</param>
    /// <param name="inProcess">Whether to answer here without looking for a service.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>The answer, a refusal included.</returns>
    public static async Task<CodeAnswer> AskAsync(CodeQuery query, bool inProcess = false, CancellationToken cancellationToken = default) {
        var target = new CodeTarget(Configuration: query.Configuration, Path: query.Solution);
        var outcome = default(CodeServiceOutcome);

        if (!inProcess && CodeServiceClient.Serves(target: target)) {
            try {
                outcome = await new CodeServiceClient(target: target).AskAsync(cancellationToken: cancellationToken, query: query).ConfigureAwait(continueOnCapturedContext: false);
            } catch (UnauthorizedAccessException) {
                outcome = new CodeServiceOutcome(Answer: null, Trouble: "access to the analysis pipe was denied. Answering in this process");
            }
            if (outcome.Answer is { } served) { return served; }
        }
        using var analysis = new CodeAnalysis(target: target);
        var answer = await analysis.AnswerAsync(cancellationToken: cancellationToken, mayBuild: true, query: query).ConfigureAwait(continueOnCapturedContext: false);
        var messages = new List<string>();

        analysis.Settle();
        if (outcome.Trouble is { } trouble) { messages.Add(item: $"{trouble}."); }
        messages.AddRange(collection: answer.Messages);
        if ((answer.ExitCode == CliExit.Refused) && (PipeTrust.Confined || (outcome.NeedsBuild is not null))) {
            messages.Add(item: $"This session is confined{((outcome.NeedsBuild is { } needed) ? $", and {needed}" : "")}. Run the same `puck {query.Verb}` command with the same arguments in {PuckPaths.Slashed(path: query.Base)} outside the sandbox.");
        }
        return answer with { Messages = messages };
    }

    /// <summary>Makes the option that keeps a verb's question in its own process.</summary>
    internal static System.CommandLine.Option<bool> InProcessOption() => new(name: "--in-process") { Description = "Answer in this process instead of asking the checkout's analysis service." };

    /// <summary>Finds the solution a question in a directory is about: the nearest one at or above it.</summary>
    /// <param name="start">The directory.</param>
    /// <returns>Its full path, or <see langword="null"/>.</returns>
    public static string? SolutionAbove(string start) =>
        RepositoryPaths.Ascend(probe: static directory => (FirstWith(directory: directory, extension: ".slnx") ?? FirstWith(directory: directory, extension: ".sln")), start: start);
    /// <summary>Chooses what a question reads: the project or solution named, else the nearest solution. A project its
    /// solution lists is read as part of it, so that one set of compiled projects answers for both.</summary>
    /// <param name="project">The project file named, or <see langword="null"/>.</param>
    /// <param name="solution">The solution file named, or <see langword="null"/>.</param>
    /// <param name="start">The directory the question is asked in.</param>
    /// <param name="refusal">Why there is nothing to read.</param>
    /// <returns>The solution or project to read, and the project to confine the answer to; or <see langword="null"/>.</returns>
    public static (string Path, string? Project)? Choose(string? project, string? solution, string start, out string refusal) {
        refusal = string.Empty;
        if ((project ?? solution) is { } named) {
            var path = Path.GetFullPath(basePath: start, path: named);

            if ((project is not null) && Directory.Exists(path: path) && (CliProjects.FindOwningProject(root: path, start: path) is { } owning)) { path = owning; }
            if (!File.Exists(path: path)) {
                refusal = $"not found: {CliPaths.ToDisplay(fullPath: path, relativeTo: start)}";
                return null;
            }
            if (project is null) { return (path, null); }
            if ((SolutionAbove(start: Path.GetDirectoryName(path: path)!) is { } around) && ProjectFactsLoader.ProjectsOf(solution: around).Contains(comparer: PuckPaths.Comparer, value: path)) { return (around, path); }
            return (path, null);
        }
        if ((SolutionAbove(start: start) ?? SolutionAbove(start: AppContext.BaseDirectory)) is { } nearest) { return (nearest, null); }
        refusal = $"no solution found above {PuckPaths.Slashed(path: start)}; pass --project <file.csproj>";
        return null;
    }
    /// <summary>Refuses a path given where a symbol's name belongs, with the command that takes the path.</summary>
    /// <param name="verb">The verb.</param>
    /// <param name="name">The argument.</param>
    /// <param name="start">The directory the question is asked in.</param>
    /// <returns>The refusal, or <see langword="null"/> when the argument can be a name.</returns>
    public static string? RefusePath(string verb, string name, string start) {
        var isProject = name.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".csproj");

        if (!isProject && (Path.GetExtension(path: name).ToLowerInvariant() is not (".cs" or ".sln" or ".slnx")) && (name.IndexOfAny(anyOf: ['/', '\\']) < 0)) { return null; }
        var full = Path.GetFullPath(basePath: start, path: name);
        var shown = PuckPaths.Slashed(path: name);
        var listed = (isProject ? PuckPaths.Slashed(path: ((Path.GetDirectoryName(path: name) is { Length: > 0 } parent) ? parent : ".")) : shown);
        var near = (Directory.Exists(path: full) ? full : (Path.GetDirectoryName(path: full) ?? start));
        var project = (isProject ? full : (Directory.Exists(path: near) ? CliProjects.FindOwningProject(start: near) : null));

        return ($"{shown} is a path, and {verb} takes a symbol's name. To list what is declared there, run 'puck declarations {listed}'." +
            ((File.Exists(path: project) && PuckPaths.IsWithin(path: project, root: (CodeTree.CheckoutOf(start: start) ?? start))) ? $" To ask about a symbol in that project alone, run 'puck {verb} <name> --project {CliPaths.ToDisplay(fullPath: project, relativeTo: start)}'." : ""));
    }

    // Extensions are compared exactly rather than by wildcard, because a "*.sln" pattern also matches ".slnx" on Windows.
    private static string? FirstWith(DirectoryInfo directory, string extension) {
        try {
            return directory.EnumerateFiles().Select(selector: static file => file.FullName).Where(predicate: file => Path.GetExtension(path: file).Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: extension)).Order(comparer: StringComparer.Ordinal).FirstOrDefault();
        } catch (Exception exception) when ((exception is UnauthorizedAccessException or IOException)) {
            // A directory on the way up that cannot be listed is not this walk's problem; keep ascending.
            return null;
        }
    }
}
