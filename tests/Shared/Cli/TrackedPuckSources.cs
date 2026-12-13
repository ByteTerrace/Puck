using Xunit;

namespace Puck.Cli.Testing;

/// <summary>The repository's tracked <c>.puck</c> sources outside the <c>experimental</c> trees, the world packages
/// under <c>worlds/</c> (which prove themselves with their own <c>test</c> blocks) and the fixtures composed from them,
/// read from git so another worktree or scratch output under the checkout is never one of them.</summary>
internal static class TrackedPuckSources {
    // Prior art: read, never built or run.
    private static readonly string[] Excluded = ["experimental"];
    // The world packages, and the counter workloads that compose the debug world, repository-relative and
    // forward-slashed: no C# law reads a world package's content.
    private static readonly string[] ExcludedRoots = ["worlds", "tests/Puck.Counters"];

    /// <summary>Returns the tracked sources under any of <paramref name="roots"/>, or every tracked source when none
    /// is named, as theory data.</summary>
    /// <param name="roots">The forward-slashed directories, relative to the repository root, to keep sources under.</param>
    /// <returns>The sources' forward-slashed paths relative to the repository root, in ordinal order.</returns>
    public static TheoryData<string> Under(params string[] roots) => new(values: Paths(roots: roots));
    /// <summary>Returns the tracked sources under any of <paramref name="roots"/>, or every tracked source when none
    /// is named.</summary>
    /// <param name="roots">The forward-slashed directories, relative to the repository root, to keep sources under.</param>
    /// <returns>The sources' forward-slashed paths relative to the repository root, in ordinal order.</returns>
    public static IReadOnlyCollection<string> Paths(params string[] roots) {
        var root = RepositoryPaths.RequireRoot();
        var found = new SortedSet<string>(comparer: StringComparer.Ordinal);
        var listing = CliGit.Run(
            arguments: ["ls-files", "-z", "--", "*.puck"],
            repository: root
        );

        Assert.True(
            condition: (listing.ExitCode == 0),
            userMessage: $"git ls-files failed: {listing.Stderr}"
        );

        foreach (var entry in listing.Stdout.Split(
            options: StringSplitOptions.RemoveEmptyEntries,
            separator: '\0'
        )) {
            var relative = entry.Trim();

            if (
                (relative.Length == 0) ||
                relative.Split('/').Any(predicate: segment => Excluded.Contains(value: segment, comparer: StringComparer.OrdinalIgnoreCase)) ||
                ExcludedRoots.Any(predicate: directory => relative.StartsWith(comparisonType: StringComparison.Ordinal, value: $"{directory}/")) ||
                ((roots.Length > 0) && !roots.Any(predicate: directory => relative.StartsWith(comparisonType: StringComparison.Ordinal, value: $"{directory}/")))
            ) {
                continue;
            }
            found.Add(item: relative);
        }

        Assert.NotEmpty(collection: found);

        return found;
    }
}
