using Xunit;

namespace Puck.Cli.Tests;

/// <summary>
/// <c>puck mcp</c> chooses its mode by subcommand: <c>operator</c> serves a client, <c>install</c> activates a build and
/// needs both its install root and build, and the hidden <c>worker</c> serves behind an installed front. The hosted
/// remote MCP is the silo's alone, so the options that once hosted it here are usage errors, and an installed front's
/// plumbing never shows in help.
/// </summary>
public sealed class McpSurfaceLawTests {
    private static (int ExitCode, string Output, string Error) Invoke(params string[] args) =>
        ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: args, root: PuckRootCommand.Create(clock: TimeProvider.System)));

    [Fact]
    public void EachModeIsASubcommandAndTheHostedModeIsGone() {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);
        var mcp = root.Subcommands.Single(predicate: static verb => (verb.Name == "mcp"));

        Assert.Equal(expected: ["install", "operator", "worker"], actual: mcp.Subcommands.Select(selector: static mode => mode.Name).Order(comparer: StringComparer.Ordinal));
        Assert.True(condition: mcp.Subcommands.Single(predicate: static mode => (mode.Name == "worker")).Hidden);
        Assert.All(collection: mcp.Subcommands.Single(predicate: static mode => (mode.Name == "operator")).Options.Where(predicate: static option => option.Name is "--install-root" or "--build-source"), action: static option => Assert.True(condition: option.Hidden));
        Assert.Equal(expected: 2, actual: Invoke("mcp", "install").ExitCode);
        Assert.Equal(expected: 2, actual: Invoke("mcp", "--silo", "silo.json", "--http", "remote.json").ExitCode);
        Assert.Equal(expected: 2, actual: Invoke("mcp", "operator", "--install-root", "install").ExitCode);

        var (helpExit, help, _) = Invoke("mcp", "operator", "--help");

        Assert.Equal(expected: 0, actual: helpExit);
        Assert.Contains(expectedSubstring: "--attach", actualString: help);
        Assert.DoesNotContain(expectedSubstring: "--install-root", actualString: help);
    }
}
