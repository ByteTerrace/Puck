using Puck.Testing;
using Xunit;

namespace Puck.Cli.Format.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck format</c> accepts multiple positional paths and wildcard globs, and guides
/// foreign <c>--include</c> guesses.</summary>
public sealed class FormatFirstGuessLawTests {
    [InlineData(true)]
    [InlineData(false)]
    [Theory]
    public void GlobSelectionHonorsQuarantineAndTheWalksIgnoredDirectories(bool git) {
        using var scratch = new TemporaryDirectory(prefix: "puck-format-glob-");

        if (git) {
            GitScratchCheckout.Initialize(repository: scratch.RootPath);
            scratch.WriteText(name: ".gitignore", text: "bin/\n");
        }
        var kept = scratch.WriteText(name: "live/One.puck", text: "let a = 1\n");

        scratch.WriteText(name: "bin/Ignored.puck", text: "let   b=2\n");
        scratch.WriteText(name: "experimental/Quarantined.puck", text: "let   c=3\n");

        foreach (var pattern in new[] { "*", "*/*.puck", "**/*.puck", "**" }) {
            var paths = Format.FormatSources.Enumerate(root: Path.Combine(path1: scratch.RootPath, path2: pattern));

            Assert.Equal(expected: [Path.GetFullPath(path: kept)], actual: paths);
        }
    }
    [Fact]
    public void FormatAcceptsMultiplePathsAndGlobsAndGuidesIncludeOption() {
        using var scratch = new TemporaryDirectory(prefix: "puck-format-fg-");
        var one = scratch.WriteText(name: "dirA/One.puck", text: "let a = 1\n");
        var two = scratch.WriteText(name: "dirB/Two.puck", text: "let b = 2\n");

        _ = scratch.WriteText(name: "dirC/Drifted.puck", text: "let   c=3\n");

        var (okExit, _, okErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["format", "--check", one, two]));

        Assert.Equal(actual: okExit, expected: CliExit.Success);
        Assert.DoesNotContain(actualString: okErr, expectedSubstring: "drifted");

        var glob = Path.Combine(path1: scratch.RootPath, path2: "dir*/*.puck");

        var (globExit, _, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["format", "--check", glob]));

        Assert.Equal(actual: globExit, expected: CliExit.Failed);

        var (incExit, _, incErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["format", "--include", one]));

        Assert.Equal(actual: incExit, expected: CliExit.Refused);
        Assert.Contains(actualString: incErr, expectedSubstring: "Pass paths positionally");
    }
}
