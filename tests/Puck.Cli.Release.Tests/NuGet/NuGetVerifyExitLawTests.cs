using Puck.Testing;
using Xunit;

namespace Puck.Cli.Release.Tests.NuGet;

/// <summary>CONTRACT UNDER TEST: <c>puck nuget verify</c> and <c>push</c> report a batch whose manifest disagrees with
/// this run as a failed check (exit 1), and push pushes nothing; before, the mismatch escaped as an exception and exited 2,
/// as an unreadable batch does.</summary>
public sealed class NuGetVerifyExitLawTests {
    [InlineData("verify")]
    [InlineData("push")]
    [Theory]
    public void AManifestOfAnotherRunIsAFailedCheck(string subcommand) {
        using var directory = new TemporaryDirectory(prefix: "puck-nuget-verify-");

        _ = directory.WriteText(name: "release.json", text: $"{{\"version\":\"0.0.0-other\",\"commit\":\"{new string(c: 'a', count: 40)}\",\"packages\":[]}}");

        var (exitCode, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["nuget", subcommand, directory.RootPath]));

        Assert.True(condition: (exitCode == CliExit.Failed), userMessage: error);
        Assert.StartsWith(expectedStartString: $"puck nuget {subcommand}: ", actualString: error, comparisonType: StringComparison.Ordinal);
    }
    [Fact]
    public void AMissingBatchIsARefusal() {
        using var directory = new TemporaryDirectory(prefix: "puck-nuget-verify-");

        Assert.Equal(expected: CliExit.Refused, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["nuget", "verify", directory.RootPath])).ExitCode);
    }
}
