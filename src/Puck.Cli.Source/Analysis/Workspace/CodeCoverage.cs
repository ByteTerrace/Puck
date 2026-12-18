using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>What an answer describes: which state of the sources, and how much of it the compiler was given.</summary>
/// <param name="State">The state's name. The same name means the same files with the same bytes.</param>
/// <param name="Commit">The commit checked out when the state was read, or <see langword="null"/> outside a checkout; the
/// state holds the edits since.</param>
/// <param name="Files">The source files read, for an answer read off syntax, which takes no project.</param>
/// <param name="Projects">The projects the answer should cover.</param>
/// <param name="Loaded">The projects that loaded.</param>
/// <param name="Gaps">What is missing from the state, one line each. An answer over a state with gaps can lack what they
/// would have added.</param>
/// <param name="Notices">What a reader may want to know that leaves nothing the project files ask for out.</param>
public sealed record CodeCoverage(string State, string? Commit, int Files, int Projects, int Loaded, IReadOnlyList<string> Gaps, IReadOnlyList<string> Notices) {
    /// <summary>Gets whether the answer covers everything asked of it.</summary>
    public bool Whole => ((Gaps.Count == 0) && (Loaded == Projects));

    /// <summary>Says it in one line.</summary>
    public string Describe() => $"{((Files > 0) ? $"{Files} files" : ((Loaded == Projects) ? $"{Projects} projects" : $"only {Loaded} of {Projects} projects"))}{(Whole ? "" : ", incomplete")}, source state {State}{((Commit is null) ? "" : $" on {Commit[..Math.Min(val1: 10, val2: Commit.Length)]}")}";
}
/// <summary>The commit a checkout is at, read from its git directory without starting git.</summary>
public static class GitHead {
    /// <summary>Reads the commit checked out where <paramref name="start"/> lies.</summary>
    /// <param name="start">A directory in the checkout.</param>
    /// <returns>The commit, or <see langword="null"/> when there is none or it is kept in a form only git reads.</returns>
    public static string? Of(string start) {
        if (CodeTree.GitDirectory(start: start) is not { } git) { return null; }
        try {
            var head = File.ReadAllText(path: Path.Combine(path1: git, path2: "HEAD")).Trim();

            if (!head.StartsWith(comparisonType: StringComparison.Ordinal, value: "ref: ")) { return Commit(text: head); }
            var reference = head["ref: ".Length..];
            var shared = Path.Combine(path1: git, path2: "commondir");
            var common = (File.Exists(path: shared) ? Path.GetFullPath(basePath: git, path: File.ReadAllText(path: shared).Trim()) : git);

            foreach (var directory in new[] { git, common }) {
                if ((Path.Combine(path1: directory, path2: reference) is { } loose) && File.Exists(path: loose)) { return Commit(text: File.ReadAllText(path: loose).Trim()); }
            }
            var packed = Path.Combine(path1: common, path2: "packed-refs");

            return (File.Exists(path: packed)
                ? Commit(text: File.ReadLines(path: packed).FirstOrDefault(predicate: line => line.EndsWith(comparisonType: StringComparison.Ordinal, value: $" {reference}"))?.Split(separator: ' ')[0])
                : null);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return null;
        }
    }

    private static string? Commit(string? text) => (((text is { Length: >= 40 }) && ContentDigest.IsLowerHexDigits(length: text.Length, text: text)) ? text : null);
}
