using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck agents</c> refuses (exit 2), before it records or starts anything, a CLI no
/// agent answers to and a run that does not exist. These laws read the checkout's shared run store and write nothing.</summary>
public sealed class AgentsVerbLawTests {
    [Fact]
    public async Task Start_refuses_a_CLI_no_agent_answers_to() {
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["agents", "start", "--cli", "no-such-cli", "--prompt", "Reply OK.", "--name", "agents-tests-never-started"]));

        Assert.Equal(expected: 2, actual: exitCode);
        Assert.Contains(expectedSubstring: "names no CLI: no-such-cli (one of agy, claude, codex)", actualString: (output + error), comparisonType: StringComparison.Ordinal);
    }
    [Theory]
    [InlineData("status")]
    [InlineData("wait")]
    [InlineData("stop")]
    public async Task A_verb_on_a_run_that_does_not_exist_is_refused(string verb) {
        var (exitCode, _, _) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["agents", verb, "agents-tests-no-such-run"]));

        Assert.Equal(expected: 2, actual: exitCode);
    }
}
