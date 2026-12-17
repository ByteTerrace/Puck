namespace Puck.Cli;

/// <summary>
/// <c>puck generate cli-inputs</c>: writes <c>build/cli.inputs</c> (<see cref="CliSources.Inputs"/>) from the CLI's
/// project graph (<see cref="ProjectClosure"/>). Line one is the launcher protocol its key needs
/// (<see cref="CliSources.Protocol"/>); the rest are the roots whose content keys a CLI build, so an edit outside the
/// CLI's closure (the World runtime, its presentation, the dashboard) never rebuilds <c>puck</c>. The launcher reads the
/// file rather than walking the graph, which would cost every launch the walk.
/// </summary>
public static class CliInputs {
    /// <summary>The file's text for a checkout's current project graph.</summary>
    /// <param name="repositoryRoot">The checkout.</param>
    /// <returns>The text, with LF line endings.</returns>
    public static string Text(string repositoryRoot) {
        // The walk adds every file directly in the root. A checked-in list names only those git lists, never a linked
        // worktree's .git file or a checkout's untracked leftovers, so every checkout generates the same text.
        var listed = CliGit.Run(repositoryRoot, "ls-files", "--cached", "--others", "--exclude-standard", "--", ":(top,glob)*").Stdout
            .Split(separator: '\n', options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(comparer: StringComparer.Ordinal);
        var roots = ProjectClosure.Walk(repositoryRoot: repositoryRoot, start: CliSources.Project).Roots.Where(predicate: root =>
            Puck.SourceTreeStamp.IsBuildInput(path: root) &&
            (root.Contains(value: '/') || listed.Contains(item: root) || Directory.Exists(path: Path.Combine(path1: repositoryRoot, path2: root))));

        return string.Concat(values: [$"{CliSources.Protocol}\n", .. roots.Select(selector: static root => (root + "\n"))]);
    }

    /// <summary>Names a checked-in file that no longer matches the project graph, whose edits under a new reference would
    /// then leave the CLI's key unchanged. A publication reports it rather than refusing, since the build itself is
    /// current and the generator needs a CLI.</summary>
    /// <param name="repositoryRoot">The checkout.</param>
    /// <returns>The warning, or null when the file matches or is absent.</returns>
    public static string? Drift(string repositoryRoot) {
        var path = Path.Combine(path1: repositoryRoot, path2: CliSources.Inputs);

        return (File.Exists(path: path) && (File.ReadAllText(path: path).ReplaceLineEndings(replacementText: "\n") != Text(repositoryRoot: repositoryRoot)))
            ? $"puck: {CliSources.Inputs} no longer matches the CLI's project graph, so some edits will not rebuild puck. Run 'puck generate cli-inputs' in {repositoryRoot}."
            : null;
    }

    private static int Run(bool check) => CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)
        ? (CliGeneratedFile.WriteOrCheck(check: check, detail: string.Empty, relativePath: CliSources.Inputs, repositoryRoot: repositoryRoot,
            source: "the CLI's project graph", text: Text(repositoryRoot: repositoryRoot), verb: "generate cli-inputs") ? CliExit.Success : CliExit.Failed)
        : CliExit.Refused;

    /// <summary>The <c>puck generate cli-inputs</c> product.</summary>
    public static CliGeneratedProduct Product { get; } = new(Create: static () => CliOptions.CheckVerb(
        checkDescription: "Check that build/cli.inputs names the CLI's project graph, without writing; exit 1 on drift.",
        description: "Write build/cli.inputs, the roots whose content keys the puck launcher's CLI build, from the CLI's project graph.",
        name: "cli-inputs",
        run: Run
    ), Run: Run);
}
