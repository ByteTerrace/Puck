using Xunit;

namespace Puck.Cli.Release.Tests.Automation;

/// <summary>CONTRACT UNDER TEST: <c>puck deployment</c> offers <c>--host</c> exactly on the subcommands that drive an
/// installed release host. Before <c>deployment</c>, <c>world release</c> declared it recursively, so prepare, qualify,
/// exercise and rehearse accepted a host and silently ignored it.</summary>
public sealed class DeploymentHostOptionLawTests {
    [InlineData("status")]
    [InlineData("finalize")]
    [InlineData("resume")]
    [InlineData("deploy")]
    [InlineData("rollback")]
    [InlineData("checkpoint")]
    [InlineData("restore")]
    [Theory]
    public void ASubcommandThatDrivesAHostOffersIt(string subcommand) {
        var (exitCode, output) = ConsoleCapture.Run(run: () => SuiteRoot.Invoke(args: ["deployment", subcommand, "--help"]));

        Assert.Equal(expected: CliExit.Success, actual: exitCode);
        Assert.Contains(expectedSubstring: "--host", actualString: output, comparisonType: StringComparison.Ordinal);
    }
    [InlineData("prepare")]
    [InlineData("qualify")]
    [InlineData("exercise")]
    [InlineData("rehearse")]
    [Theory]
    public void ASubcommandThatDrivesNoHostRefusesIt(string subcommand) {
        var (exitCode, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["deployment", subcommand, "--host", "azure"]));

        Assert.Equal(expected: CliExit.Refused, actual: exitCode);
        Assert.Contains(expectedSubstring: "'--host'", actualString: error, comparisonType: StringComparison.Ordinal);
    }
}
