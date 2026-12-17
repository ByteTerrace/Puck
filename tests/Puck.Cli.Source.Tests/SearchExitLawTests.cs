using Puck.Testing;
using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>
/// <c>puck search</c> never reports an answer that missed input as whole: a file it could not read turns "no match"
/// and a printed match into exit 2, naming the file, while <c>-q</c>, which asks only whether a match exists, keeps a
/// match it found.
/// </summary>
public sealed class SearchExitLawTests {
    private static (int Exit, string Error) Search(string root, params string[] arguments) {
        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", .. arguments, root]));

        return (exit, error);
    }
    // A file held open for exclusive use cannot be opened again, the way an unreadable file refuses a reader.
    private static FileStream Hold(string path) => new(access: FileAccess.ReadWrite, mode: FileMode.Open, path: path, share: FileShare.None);
    private static TemporaryDirectory Tree() {
        var scratch = new TemporaryDirectory(prefix: "puck-search-");

        File.WriteAllText(path: Path.Combine(path1: scratch.RootPath, path2: "found.txt"), contents: "a needle here\n");
        File.WriteAllText(path: Path.Combine(path1: scratch.RootPath, path2: "held.txt"), contents: "nothing\n");

        return scratch;
    }

    [Fact]
    public void OnlyFileListingCanOmitThePattern() {
        var (exit, output, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search"]));

        Assert.Equal(expected: CliExit.Refused, actual: exit);
        Assert.Empty(collection: output);
        Assert.Contains(expectedSubstring: "pattern", actualString: error, comparisonType: StringComparison.OrdinalIgnoreCase);
        Assert.Contains(expectedSubstring: "--files", actualString: error);

        using var scratch = Tree();
        var (listed, paths, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "--files", scratch.RootPath]));

        Assert.Equal(expected: CliExit.Success, actual: listed);
        Assert.Contains(expectedSubstring: "found.txt", actualString: paths);
        Assert.Contains(expectedSubstring: "held.txt", actualString: paths);
    }
    [Fact]
    public void NoMatchIsExitOneOnlyWhenEveryFileWasRead() {
        using var scratch = Tree();

        Assert.Equal(expected: 1, actual: Search(arguments: ["absent"], root: scratch.RootPath).Exit);
        using (Hold(path: Path.Combine(path1: scratch.RootPath, path2: "held.txt"))) {
            var (exit, error) = Search(arguments: ["absent"], root: scratch.RootPath);

            Assert.Equal(expected: 2, actual: exit);
            Assert.Contains(expectedSubstring: "held.txt", actualString: error);
        }
    }
    [Fact]
    public void AMatchBesideAnUnreadFileIsIncompleteUnlessOnlyExistenceWasAsked() {
        using var scratch = Tree();
        using var held = Hold(path: Path.Combine(path1: scratch.RootPath, path2: "held.txt"));

        Assert.Equal(expected: 2, actual: Search(arguments: ["needle"], root: scratch.RootPath).Exit);
        Assert.Equal(expected: 0, actual: Search(arguments: ["-q", "needle"], root: scratch.RootPath).Exit);
    }
}
