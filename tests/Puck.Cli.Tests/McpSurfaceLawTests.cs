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

        Assert.Equal(expected: ["install", "operator", "wait", "worker"], actual: mcp.Subcommands.Select(selector: static mode => mode.Name).Order(comparer: StringComparer.Ordinal));
        Assert.Equal(expected: 2, actual: Invoke("mcp", "wait").ExitCode);
        Assert.Equal(expected: 2, actual: Invoke("mcp", "operator", "--tool-timeout", "0").ExitCode);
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

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void The_shell_wait_reads_a_record_outside_its_own_temp_directory_and_reports_attention(int exit) {
        using var directory = new Puck.Testing.TemporaryDirectory(prefix: "puck-recall-");
        var id = Guid.NewGuid().ToString("N");
        var path = directory.PathOf(name: $"{id}.json");
        File.WriteAllText(path, $$$"""{"kind":"relay","answer":{"structuredContent":{"status":"completed","relay":{"exitCode":{{{exit}}} } } } }""");
        var (code, output, _) = Invoke("mcp", "wait", path);
        Assert.Equal(exit, code);
        Assert.Equal(id, System.Text.Json.JsonElement.Parse(output).GetProperty("operationId").GetString());
    }
}
