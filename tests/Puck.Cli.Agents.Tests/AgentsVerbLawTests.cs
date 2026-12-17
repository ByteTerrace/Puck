using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck agents</c> refuses (exit 2), before it records or starts anything, a CLI no
/// agent answers to and a run that does not exist, and says which. These laws read the checkout's shared run store and
/// write nothing to it.</summary>
public sealed class AgentsVerbLawTests {
    private const string Missing = "agents-tests-no-such-run";

    [Fact]
    public async Task A_relay_wait_names_the_missing_run_in_one_JSON_answer() {
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["agents", "wait", Missing, "--relay", "--json"]));
        var answer = System.Text.Json.JsonElement.Parse(output);

        Assert.Equal(2, exitCode);
        Assert.Equal("no-run", answer.GetProperty("reason").GetString());
        Assert.Equal(Missing, answer.GetProperty("id").GetString());
        Assert.Empty(error);
    }

    [Theory]
    [InlineData("wait", "--seconds", "4294967", true)]
    [InlineData("wait", "--seconds", "4294968", false)]
    [InlineData("prune", "--days", "0", true)]
    [InlineData("prune", "--days", "-1", false)]
    [InlineData("prune", "--days", "2147483647", false)]
    public void Age_and_wait_arguments_must_fit_their_clocks(string verb, string option, string count, bool valid) {
        string[] arguments = ["agents", verb, .. (verb == "wait" ? new[] { Missing } : Array.Empty<string>()), option, count];
        var result = SuiteRoot.Create().Parse(arguments);

        Assert.Equal(valid, (CliRoot.UsageErrors(result: result).Length == 0));
    }

    private static string StoreRoot() => (AgentRunStore.Of(checkout: Environment.CurrentDirectory)?.Root ?? throw new InvalidOperationException(message: $"{Environment.CurrentDirectory} is in no git repository."));

    [Theory]
    [InlineData("start")]
    [InlineData("relay")]
    public void The_CLI_gets_only_the_arguments_after_the_separator_in_order(string verb) {
        string[] prefix = ["agents", verb, .. (verb == "start" ? new[] { "--prompt", "go" } : new[] { "run" }), "--cli", "codex"];
        string[] extra = ["--model", "two words", "--json", "-x", "--flag=value"];
        var root = SuiteRoot.Create();
        var parsed = root.Parse(args: [.. prefix, "--timeout-minutes", "5", "--", .. extra]);
        var forwarded = Assert.Single(parsed.CommandResult.Command.Arguments.OfType<CliForwardedArgument>());

        Assert.Empty(CliRoot.UsageErrors(result: parsed));
        Assert.Equal(extra, parsed.GetValue(argument: forwarded));
        Assert.NotEmpty(CliRoot.UsageErrors(result: root.Parse(args: [.. prefix, "--timeout-minutes", "0"])));
        Assert.NotEmpty(CliRoot.UsageErrors(result: root.Parse(args: [.. prefix, "--timeout-minutes", "71583"])));
        Assert.NotEmpty(CliRoot.UsageErrors(result: root.Parse(args: [.. prefix, "--arg", "value"])));
        Assert.NotEmpty(CliRoot.UsageErrors(result: root.Parse(args: [.. prefix, "value"])));
    }
    [Fact]
    public async Task Start_refuses_a_CLI_no_agent_answers_to_and_records_nothing() {
        const string Name = "agents-tests-never-started";
        var run = Path.Combine(path1: StoreRoot(), path2: Name);

        Assert.False(condition: Directory.Exists(path: run));
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["agents", "start", "--cli", "no-such-cli", "--prompt", "Reply OK.", "--name", Name]));

        Assert.Equal(expected: 2, actual: exitCode);
        Assert.Contains(expectedSubstring: "names no CLI: no-such-cli (one of agy, claude, codex)", actualString: (output + error), comparisonType: StringComparison.Ordinal);
        Assert.False(condition: Directory.Exists(path: run));
    }
    [Fact]
    public async Task Start_refuses_before_creating_a_new_worktree_and_requires_new_worktree_for_base() {
        const string Branch = "agents-tests-never-created";
        var root = SuiteRoot.Create();

        Assert.NotEmpty(CliRoot.UsageErrors(result: root.Parse(args: ["agents", "start", "--cli", "codex", "--base", "HEAD", "--prompt", "go"])));
        Assert.Empty(CliRoot.UsageErrors(result: root.Parse(args: ["agents", "start", "--cli", "codex", "--new-worktree", Branch, "--base", "HEAD", "--prompt", "go"])));
        var worktree = Path.GetFullPath(path: Path.Combine(path1: StoreRoot(), path2: "..", path3: "worktrees", path4: Branch));

        Assert.False(condition: Directory.Exists(path: worktree));
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["agents", "start", "--cli", "no-such-cli", "--new-worktree", Branch, "--prompt", "Reply OK."]));

        Assert.Equal(expected: 2, actual: exitCode);
        Assert.Contains(expectedSubstring: "names no CLI: no-such-cli", actualString: (output + error), comparisonType: StringComparison.Ordinal);
        Assert.False(condition: Directory.Exists(path: worktree));
    }
    [Theory]
    [InlineData("status", "no run is named agents-tests-no-such-run.")]
    [InlineData("wait", "no run is named agents-tests-no-such-run.")]
    [InlineData("stop", "no run is named agents-tests-no-such-run.")]
    [InlineData("send", "no run is named agents-tests-no-such-run.")]
    public async Task A_verb_on_a_run_that_does_not_exist_is_refused(string verb, string why) {
        string[] args = ((verb == "send") ? ["agents", verb, Missing, "--prompt", "hello"] : ["agents", verb, Missing]);
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: args));

        Assert.Equal(expected: 2, actual: exitCode);
        Assert.Contains(expectedSubstring: why, actualString: (output + error), comparisonType: StringComparison.Ordinal);
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: StoreRoot(), path2: Missing)));
    }
    [Fact]
    public async Task Relay_reads_a_plan_and_refuses_a_leg_no_agent_answers_to_before_it_records_anything() {
        var root = SuiteRoot.Create();
        string[] relay = ["agents", "relay", Missing, "--cli", "codex"];

        Assert.Empty(CliRoot.UsageErrors(result: root.Parse(args: [.. relay, "--then", "agy:m:e", "--then", "claude", "--cycle", "--max-legs", "4"])));
        Assert.NotEmpty(CliRoot.UsageErrors(result: root.Parse(args: [.. relay, "--cycle", "--max-legs", "1"])));
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: [.. relay, "--then", "no-such-cli"]));

        Assert.Equal(expected: 2, actual: exitCode);
        Assert.Contains(expectedSubstring: "--then no-such-cli: names no CLI: no-such-cli (one of agy, claude, codex).", actualString: (output + error), comparisonType: StringComparison.Ordinal);
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: StoreRoot(), path2: Missing)));
    }
    [Theory]
    [InlineData("probe", "--before")]
    [InlineData("stats", "--runs --before")]
    public async Task A_page_before_a_run_that_does_not_exist_is_refused(string verb, string options) {
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["agents", verb, .. options.Split(separator: ' '), Missing]));

        Assert.Equal(expected: 2, actual: exitCode);
        Assert.Contains(expectedSubstring: $"--before: no run is named {Missing}.", actualString: (output + error), comparisonType: StringComparison.Ordinal);
        Assert.NotEmpty(CliRoot.UsageErrors(result: SuiteRoot.Create().Parse(args: ["agents", "stats", "--before", Missing])));
    }
    [Fact]
    public async Task Probe_refuses_a_CLI_no_agent_answers_to() {
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["agents", "probe", "--cli", "no-such-cli"]));

        Assert.Equal(expected: 2, actual: exitCode);
        Assert.Contains(expectedSubstring: "--cli: names no CLI: no-such-cli (one of agy, claude, codex).", actualString: (output + error), comparisonType: StringComparison.Ordinal);
    }

    [Fact]
    public void Worktree_timeout_says_it_timed_out() {
        var timeout = TimeSpan.FromMinutes(minutes: 5);

        Assert.Equal(expected: "git worktree add timed out after 5 minutes.", actual: AgentWorktree.Failure(add: new Puck.Abstractions.ChildProcessResult(ExitCode: -1, Stderr: string.Empty, Stdout: string.Empty, TimedOut: true), timeout: timeout));
        Assert.Equal(expected: "git worktree add timed out after 5 minutes: partial", actual: AgentWorktree.Failure(add: new Puck.Abstractions.ChildProcessResult(ExitCode: -1, Stderr: " partial \n", Stdout: string.Empty, TimedOut: true), timeout: timeout));
        Assert.Equal(expected: "git worktree add exited 128: fatal: branch exists", actual: AgentWorktree.Failure(add: new Puck.Abstractions.ChildProcessResult(ExitCode: 128, Stderr: "fatal: branch exists", Stdout: string.Empty, TimedOut: false), timeout: timeout));
        Assert.Equal(expected: "git worktree add exited 1.", actual: AgentWorktree.Failure(add: new Puck.Abstractions.ChildProcessResult(ExitCode: 1, Stderr: string.Empty, Stdout: string.Empty, TimedOut: false), timeout: timeout));
    }
}
