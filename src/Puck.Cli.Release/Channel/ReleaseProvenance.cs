using System.Globalization;

namespace Puck.Cli.Channel;

/// <summary>What a release is made from: its commit, how many commits of the branch it is measured against it lacks, and the
/// branches merged into it last. A release says it when it is made, its player builds record it, and every run of it names
/// it in its log, so a build made from a branch behind the one everybody tests is noticed before anybody installs it.</summary>
/// <param name="Commit">The commit the release is made from.</param>
/// <param name="Base">The branch it is measured against.</param>
/// <param name="Behind">The commits of <paramref name="Base"/> the commit lacks that change a file a release is made from:
/// all but those that touch only documentation.</param>
/// <param name="Newest">The newest of those, as <c>&lt;hash&gt; &lt;subject&gt;</c>, or <see langword="null"/>.</param>
/// <param name="Merged">The branches merged into the commit last, newest first.</param>
public sealed record ReleaseProvenance(string Commit, string Base, int Behind, string? Newest, IReadOnlyList<string> Merged) {
    /// <summary>Reads a checkout's provenance.</summary>
    /// <param name="repository">The checkout.</param>
    /// <param name="baseBranch">The branch to measure against.</param>
    /// <param name="provenance">The provenance.</param>
    /// <param name="why">Why it cannot be read, or <see langword="null"/>.</param>
    /// <returns>Whether it was read.</returns>
    public static bool TryRead(string repository, string baseBranch, out ReleaseProvenance? provenance, out string? why) {
        provenance = null;
        if (!CliGit.TryResolveCommit(repository: repository, resolved: out var commit, revision: "HEAD")) { why = "the checkout has no commit"; return false; }
        if (!CliGit.TryResolveCommit(repository: repository, resolved: out _, revision: baseBranch)) { why = $"names no branch '{baseBranch}' in this checkout"; return false; }

        // Each missing commit with the files it touches; one that touches documentation alone changes no release.
        var missing = Lines(repository: repository, arguments: ["log", "--format=%x01%h %s", "--name-only", $"HEAD..{baseBranch}"])
            .Aggregate(seed: new List<(string Commit, List<string> Paths)>(), func: static (commits, line) => {
                if (line.StartsWith(value: '\u0001')) { commits.Add(item: (line[1..], [])); } else if (commits.Count > 0) { commits[^1].Paths.Add(item: line); }
                return commits;
            })
            .Where(predicate: static commit => ((commit.Paths.Count == 0) || commit.Paths.Any(predicate: Ships)))
            .Select(selector: static commit => commit.Commit)
            .ToList();
        // The newest merges the commit holds, as git words their messages, the base's included and the base itself not.
        var merged = Lines(repository: repository, arguments: ["log", "--merges", "-40", "--format=%s", "HEAD"])
            .Select(selector: static subject => (subject.StartsWith(comparisonType: StringComparison.Ordinal, value: "Merge branch '") && (subject.IndexOf(value: '\'', startIndex: 14) is > 14 and var end)) ? subject[14..end] : null)
            .OfType<string>().Where(predicate: name => !string.Equals(a: name, b: baseBranch, comparisonType: StringComparison.Ordinal)).Distinct(comparer: StringComparer.Ordinal).Take(count: 5).ToArray();

        provenance = new ReleaseProvenance(Base: baseBranch, Behind: missing.Count, Commit: commit, Merged: merged, Newest: missing.FirstOrDefault());
        why = null;
        return true;
    }

    /// <summary>Gets the one line a release, its build record and its runs say.</summary>
    public string Line => string.Create(provider: CultureInfo.InvariantCulture, handler: $"commit {Commit[..Math.Min(val1: 10, val2: Commit.Length)]}, {((Behind == 0) ? $"up to date with {Base}" : $"{Behind} commit(s) behind {Base}")}{((Merged.Count == 0) ? string.Empty : $"; last merged {string.Join(separator: ", ", values: Merged)}")}");

    /// <summary>Returns whether a release can be made from a file: every file but documentation, the worlds included.</summary>
    /// <param name="path">The file's path in the checkout, slashed.</param>
    /// <returns>Whether it can change a release.</returns>
    public static bool Ships(string path) => !(path.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".md") || path.StartsWith(comparisonType: StringComparison.Ordinal, value: "docs/") || path.StartsWith(comparisonType: StringComparison.Ordinal, value: ".claude/"));

    private static List<string> Lines(string repository, IReadOnlyList<string> arguments) {
        var result = CliGit.Run(arguments: [.. arguments], repository: repository);

        return ((result.ExitCode == 0) ? [.. result.Stdout.Split(options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries, separator: '\n')] : []);
    }
}
