using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck test</c> reads every kind of proof a path names — a canary directory, a
/// disclosure fixture, and a <c>.puck</c> world with a fixture beside it — as one selection, plans it without booting
/// anything, and refuses (exit 2) an option the selection holds no proof of its kind for, or a selection of
/// nothing.</summary>
public sealed class TestSelectionLawTests {
    private static string Repository(string path) => Path.Combine(path1: RepositoryPaths.RequireRoot(), path2: path);
    // The text plan, since --json swaps the process-wide standard output, which concurrent laws capture through.
    private static (int ExitCode, string Output, string Error) Plan(params string[] arguments) => ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["test", "--plan", .. arguments]));

    [Fact]
    public void AWorldWithAFixtureBesideItIsThatFixturesProofAndACanaryDirectoryIsACanary() {
        var (exitCode, output, error) = Plan(Repository(path: "worlds/debug/hearts-disclosure.puck"), Repository(path: "tests/Puck.World.Canaries/self-update"));

        Assert.True(condition: (exitCode == 0), userMessage: error);
        Assert.Contains(actualString: output, expectedSubstring: "test: selected 0 test world(s), 1 canary and 1 disclosure fixture(s); skipped 0 by --filter.");
        Assert.Contains(actualString: output, expectedSubstring: "test plan disclosure hearts-disclosure: variants=[");
        Assert.Contains(actualString: output, expectedSubstring: "test plan canary self-update: ");
        Assert.DoesNotContain(actualString: output, expectedSubstring: "test plan world ");
    }
    [Fact]
    public void TheFixtureItselfAndTheWorldBesideItAreOneProof() {
        var (exitCode, output, error) = Plan(Repository(path: "worlds/debug/hearts-disclosure.puck"), Repository(path: "worlds/debug/hearts-disclosure.disclosure.json"));

        Assert.True(condition: (exitCode == 0), userMessage: error);
        Assert.Contains(actualString: output, expectedSubstring: "0 canaries and 1 disclosure fixture(s)");
    }
    [InlineData("--reproduce", "judges test worlds")]
    [InlineData("--workers", "judges test worlds", "1,2")]
    [InlineData("--seed", "redraws a disclosure fixture's fuzz", "3")]
    [Theory]
    public void AnOptionWithoutAProofOfItsKindRefuses(string option, string refusal, string? value = null) {
        var (exitCode, _, error) = Plan([Repository(path: "tests/Puck.World.Canaries/self-update"), option, .. ((value is null) ? Array.Empty<string>() : [value])]);

        Assert.Equal(actual: exitCode, expected: CliExit.Refused);
        Assert.Contains(actualString: error, expectedSubstring: $"puck test: {option}: {refusal}");
    }
    [Fact]
    public void AFilterThatSelectsNothingRefuses() {
        var (exitCode, _, error) = Plan(Repository(path: "tests/Puck.World.Canaries/self-update"), "--filter", "absent");

        Assert.Equal(actual: exitCode, expected: CliExit.Refused);
        Assert.Contains(actualString: error, expectedSubstring: "selects no test world, canary or disclosure fixture");
    }
}
