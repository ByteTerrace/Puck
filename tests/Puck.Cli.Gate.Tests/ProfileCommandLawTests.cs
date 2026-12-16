using Xunit;

namespace Puck.Cli.Gate.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck profile allocations</c> and <c>puck profile samples</c> read exactly one trace, a
/// process to record (<c>--pid</c>) or a trace already taken (<c>--trace</c>), and refuse (exit 2, nothing on standard
/// output) under their own names when the trace cannot be named or read.</summary>
public sealed class ProfileCommandLawTests {
    [InlineData("allocations")]
    [InlineData("samples")]
    [Theory]
    public async Task ATraceIsNamedExactlyOnce(string subcommand) {
        using var directory = new Puck.Testing.TemporaryDirectory(prefix: "puck-profile-law-");
        var trace = directory.WriteText(name: "taken.nettrace", text: "not a trace");

        foreach (var arguments in (string[][])[[], ["--pid", "1", "--trace", trace]]) {
            var result = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["profile", subcommand, .. arguments]));

            Assert.Equal(expected: CliExit.Refused, actual: result.ExitCode);
            Assert.Empty(collection: result.Output);
            Assert.Contains(expectedSubstring: $"puck profile {subcommand}: the trace: name exactly one of --pid and --trace.", actualString: result.Error);
        }
    }
    [InlineData("allocations")]
    [InlineData("samples")]
    [Theory]
    public async Task AnUnreadableTraceIsRefusedByItsPath(string subcommand) {
        using var directory = new Puck.Testing.TemporaryDirectory(prefix: "puck-profile-law-");
        var missing = directory.PathOf(name: "missing.nettrace");
        var result = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["profile", subcommand, "--trace", missing]));

        Assert.Equal(expected: CliExit.Refused, actual: result.ExitCode);
        Assert.Empty(collection: result.Output);
        Assert.Contains(expectedSubstring: $"puck profile {subcommand}: {missing}: ", actualString: result.Error);
    }
}
