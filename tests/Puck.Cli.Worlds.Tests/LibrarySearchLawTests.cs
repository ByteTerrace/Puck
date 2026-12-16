using Puck.Testing;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>
/// <c>puck library &lt;terms&gt;</c> never reads a library source that did not parse as one with nothing to match: the
/// source is named on standard error and the search exits 2, whether or not the sources that did parse matched. Its
/// standard output carries the matches alone, as text or one JSON object each.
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
        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["library", "--in", directory, term]));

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
    // The count is a note on standard error, so standard output is the matches alone; --json writes each match as one
    // object a caller parses without filtering, and a directory that does not exist is a refusal, not an empty answer.
    [Fact]
    public void StandardOutputCarriesTheMatchesAloneAsTextOrJson() {
        using var scratch = new TemporaryDirectory(prefix: "puck-library-");

        File.WriteAllText(path: Path.Combine(path1: scratch.RootPath, path2: "lantern.puck"), contents: Declares);

        var (textExit, text, textError) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["library", "--in", scratch.RootPath, "lantern"]));

        Assert.Equal(expected: 0, actual: textExit);
        Assert.StartsWith(expectedStartString: "template lanternSlot(name)", actualString: text);
        Assert.DoesNotContain(expectedSubstring: "match", actualString: text);
        Assert.Contains(expectedSubstring: "1 of 1 declaration(s) match", actualString: textError);

        var (jsonExit, json, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["library", "--in", scratch.RootPath, "--json", "lantern"]));
        var record = System.Text.Json.JsonDocument.Parse(json: json.Trim()).RootElement;

        Assert.Equal(expected: 0, actual: jsonExit);
        Assert.Equal(expected: "template", actual: record.GetProperty(propertyName: "kind").GetString());
        Assert.Equal(expected: "lanternSlot", actual: record.GetProperty(propertyName: "name").GetString());
        Assert.Equal(expected: 2, actual: record.GetProperty(propertyName: "line").GetInt32());
        Assert.Equal(expected: 2, actual: Search(directory: Path.Combine(path1: scratch.RootPath, path2: "absent"), term: "lantern").Exit);
    }
}
