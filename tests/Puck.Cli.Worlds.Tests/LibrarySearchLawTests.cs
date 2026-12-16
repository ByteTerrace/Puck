using Puck.Testing;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>
/// <c>puck library search</c> never reads a library source that did not parse as one with nothing to match: the source
/// is named on standard error and the search exits 2, whether or not the sources that did parse matched.
/// </summary>
public sealed class LibrarySearchLawTests {
    private const string Declares = """
        // Declares a lantern slot under the given name.
        template lanternSlot(name) {
          state {
            world {
              slot name: Int = 0
            }
          }
        }

        """;

    private static (int Exit, string Error) Search(string directory, string term) {
        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["library", "search", "--in", directory, term]));

        return (exit, error);
    }

    [Fact]
    public void AnUnparsedSourceTurnsTheAnswerIntoARefusal() {
        using var scratch = new TemporaryDirectory(prefix: "puck-library-");

        File.WriteAllText(path: Path.Combine(path1: scratch.RootPath, path2: "lantern.puck"), contents: Declares);
        Assert.Equal(expected: 0, actual: Search(directory: scratch.RootPath, term: "lantern").Exit);
        Assert.Equal(expected: 1, actual: Search(directory: scratch.RootPath, term: "absent").Exit);

        File.WriteAllText(path: Path.Combine(path1: scratch.RootPath, path2: "broken.puck"), contents: "template broken( {\n");

        var (missed, error) = Search(directory: scratch.RootPath, term: "absent");

        Assert.Equal(expected: 2, actual: missed);
        Assert.Contains(expectedSubstring: "broken.puck", actualString: error);
        Assert.Equal(expected: 2, actual: Search(directory: scratch.RootPath, term: "lantern").Exit);
    }
}
