using Xunit;

namespace Puck.Cli.Release.Tests.Automation;

/// <summary>CONTRACT UNDER TEST: each shipping verb answers <c>--help</c> with its own usage and runs nothing. The usage
/// line is what proves the verb exists: an unknown verb given <c>--help</c> prints the root's help and exits 0 as well,
/// which is how a help law over verbs this suite never composed passed before.</summary>
public sealed class ShipVerbHelpLawTests {
    [InlineData("artifacts")]
    [InlineData("assemble")]
    [InlineData("channel")]
    [InlineData("deployment")]
    [InlineData("nuget")]
    [InlineData("official")]
    [InlineData("silo")]
    [Theory]
    public void HelpPrintsTheVerbsOwnUsageAndRunsNothing(string verb) {
        var (exitCode, output) = ConsoleCapture.Run(run: () => SuiteRoot.Invoke(args: [verb, "--help"]));

        Assert.Equal(expected: CliExit.Success, actual: exitCode);
        Assert.Contains(expectedSubstring: $"puck {verb} [command]", actualString: output, comparisonType: StringComparison.Ordinal);
    }
}
