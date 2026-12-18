using Puck.Hosting;
using Puck.Testing;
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

        Assert.Equal(actual: exitCode, expected: 2);
        Assert.Equal("no-run", answer.GetProperty(propertyName: "reason").GetString());
        Assert.Equal(Missing, answer.GetProperty(propertyName: "id").GetString());
        Assert.Empty(value: error);
    }
    [InlineData("wait", "--seconds", "4294967", true)]
    [InlineData("wait", "--seconds", "4294968", false)]
    [InlineData("prune", "--days", "0", true)]
    [InlineData("prune", "--days", "-1", false)]
    [InlineData("prune", "--days", "2147483647", false)]
    [Theory]
    public void Age_and_wait_arguments_must_fit_their_clocks(string verb, string option, string count, bool valid) {
        string[] arguments = ["agents", verb, .. ((verb == "wait") ? new[] { Missing } : Array.Empty<string>()), option, count];
        var result = SuiteRoot.Create().Parse(arguments);

        Assert.Equal(valid, (CliRoot.UsageErrors(result: result).Length == 0));
    }

    private static string StoreRoot() => (AgentRunStore.Of(checkout: Environment.CurrentDirectory)?.Root ?? throw new InvalidOperationException(message: $"{Environment.CurrentDirectory} is in no git repository."));

    [InlineData("start")]
    [InlineData("relay")]
    [Theory]
    public void The_CLI_gets_only_the_arguments_after_the_separator_in_order(string verb) {
        string[] prefix = ["agents", verb, .. ((verb == "start") ? new[] { "--prompt", "go" } : new[] { "run" }), "--cli", "codex"];
        string[] extra = ["--model", "two words", "--json", "-x", "--flag=value"];
        var root = SuiteRoot.Create();
        var parsed = root.Parse(args: [.. prefix, "--timeout-minutes", "5", "--", .. extra]);
        var forwarded = Assert.Single(collection: parsed.CommandResult.Command.Arguments.OfType<CliForwardedArgument>());

        Assert.Empty(collection: CliRoot.UsageErrors(result: parsed));
        Assert.Equal(extra, parsed.GetValue(argument: forwarded));
        Assert.NotEmpty(collection: CliRoot.UsageErrors(result: root.Parse(args: [.. prefix, "--timeout-minutes", "0"])));
        Assert.NotEmpty(collection: CliRoot.UsageErrors(result: root.Parse(args: [.. prefix, "--timeout-minutes", "71583"])));
        Assert.NotEmpty(collection: CliRoot.UsageErrors(result: root.Parse(args: [.. prefix, "--arg", "value"])));
        Assert.NotEmpty(collection: CliRoot.UsageErrors(result: root.Parse(args: [.. prefix, "value"])));
    }
    [Fact]
    public async Task Start_refuses_a_CLI_no_agent_answers_to_and_records_nothing() {
        const string Name = "agents-tests-never-started";
        var run = Path.Combine(path1: StoreRoot(), path2: Name);

        Assert.False(condition: Directory.Exists(path: run));
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["agents", "start", "--cli", "no-such-cli", "--prompt", "Reply OK.", "--name", Name]));

        Assert.Equal(actual: exitCode, expected: 2);
        Assert.Contains(actualString: (output + error), comparisonType: StringComparison.Ordinal, expectedSubstring: "names no CLI: no-such-cli (one of agy, claude, codex)");
        Assert.False(condition: Directory.Exists(path: run));
    }
    [Fact]
    public async Task Start_refuses_before_creating_a_new_worktree_and_requires_new_worktree_for_base() {
        const string Branch = "agents-tests-never-created";
        var root = SuiteRoot.Create();

        Assert.NotEmpty(collection: CliRoot.UsageErrors(result: root.Parse(args: ["agents", "start", "--cli", "codex", "--base", "HEAD", "--prompt", "go"])));
        Assert.Empty(collection: CliRoot.UsageErrors(result: root.Parse(args: ["agents", "start", "--cli", "codex", "--new-worktree", Branch, "--base", "HEAD", "--prompt", "go"])));
        var worktree = Path.GetFullPath(path: Path.Combine(path1: StoreRoot(), path2: "..", path3: "worktrees", path4: Branch));

        Assert.False(condition: Directory.Exists(path: worktree));
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["agents", "start", "--cli", "no-such-cli", "--new-worktree", Branch, "--prompt", "Reply OK."]));

        Assert.Equal(actual: exitCode, expected: 2);
        Assert.Contains(actualString: (output + error), comparisonType: StringComparison.Ordinal, expectedSubstring: "names no CLI: no-such-cli");
        Assert.False(condition: Directory.Exists(path: worktree));
    }
    [InlineData("status", "no run is named agents-tests-no-such-run.")]
    [InlineData("wait", "no run is named agents-tests-no-such-run.")]
    [InlineData("stop", "no run is named agents-tests-no-such-run.")]
    [InlineData("send", "no run is named agents-tests-no-such-run.")]
    [Theory]
    public async Task A_verb_on_a_run_that_does_not_exist_is_refused(string verb, string why) {
        string[] args = ((verb == "send") ? ["agents", verb, Missing, "--prompt", "hello"] : ["agents", verb, Missing]);

        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: args));

        Assert.Equal(actual: exitCode, expected: 2);
        Assert.Contains(actualString: (output + error), comparisonType: StringComparison.Ordinal, expectedSubstring: why);
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: StoreRoot(), path2: Missing)));
    }
    [Fact]
    public async Task Relay_reads_a_plan_and_refuses_a_leg_no_agent_answers_to_before_it_records_anything() {
        var root = SuiteRoot.Create();
        string[] relay = ["agents", "relay", Missing, "--cli", "codex"];

        Assert.Empty(collection: CliRoot.UsageErrors(result: root.Parse(args: [.. relay, "--then", "agy:m:e", "--then", "claude", "--cycle", "--max-legs", "4"])));
        Assert.NotEmpty(collection: CliRoot.UsageErrors(result: root.Parse(args: [.. relay, "--cycle", "--max-legs", "1"])));
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: [.. relay, "--then", "no-such-cli"]));

        Assert.Equal(actual: exitCode, expected: 2);
        Assert.Contains(actualString: (output + error), comparisonType: StringComparison.Ordinal, expectedSubstring: "--then no-such-cli: names no CLI: no-such-cli (one of agy, claude, codex).");
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: StoreRoot(), path2: Missing)));
    }
    [InlineData("probe", "--before")]
    [InlineData("stats", "--runs --before")]
    [Theory]
    public async Task A_page_before_a_run_that_does_not_exist_is_refused(string verb, string options) {
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["agents", verb, .. options.Split(separator: ' '), Missing]));

        Assert.Equal(actual: exitCode, expected: 2);
        Assert.Contains(actualString: (output + error), comparisonType: StringComparison.Ordinal, expectedSubstring: $"--before: no run is named {Missing}.");
        Assert.NotEmpty(collection: CliRoot.UsageErrors(result: SuiteRoot.Create().Parse(args: ["agents", "stats", "--before", Missing])));
    }
    [Fact]
    public async Task Probe_refuses_a_CLI_no_agent_answers_to() {
        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["agents", "probe", "--cli", "no-such-cli"]));

        Assert.Equal(actual: exitCode, expected: 2);
        Assert.Contains(actualString: (output + error), comparisonType: StringComparison.Ordinal, expectedSubstring: "--cli: names no CLI: no-such-cli (one of agy, claude, codex).");
    }
    [Fact]
    public async Task Worktree_timeout_removes_the_partial_checkout_and_allows_the_same_name_again() {
        using var checkout = new GitScratchCheckout();

        checkout.Write(name: ".claude/skills/example", text: "skill");
        checkout.Write(name: ".githooks/example", text: "hook");
        checkout.Write(name: ".gitattributes", text: "file filter=stall\n");
        checkout.Write(name: "file", text: "base");
        var baseline = checkout.Commit(message: "base");

        checkout.Write(name: "file", text: "later");
        checkout.Commit(message: "later");
        var other = checkout.AddWorktree(detached: true, name: "unrelated", revision: baseline);
        var before = checkout.Git("worktree", "list", "--porcelain");
        var clock = new VirtualClock();
        var token = TestContext.Current.CancellationToken;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token: token);

        limit.CancelAfter(delay: TimeSpan.FromSeconds(seconds: 30));
        // Stop a real git add while it populates the index, after registration and before it unlocks.
        checkout.Git("config", "filter.stall.smudge", "echo ready > \"$(git rev-parse --git-common-dir)/ready\" && exec sleep 60");
        var common = Path.Combine(path1: checkout.Root, path2: ".git");
        using var signal = new DirectoryChangeSignal(filter: "ready");

        signal.Watch(directories: [common]);
        var creating = AgentWorktree.CreateAsync(baseRef: baseline, cancellationToken: limit.Token, checkout: checkout.Root, clock: clock, name: "trial");

        while (!File.Exists(path: Path.Combine(path1: common, path2: "ready"))) {
            if (signal.TakeChanged()) { continue; }
            await signal.WhenChanged().WaitAsync(cancellationToken: limit.Token);
        }
        await clock.ExpireAsync(ct: limit.Token, dueTime: TimeSpan.FromMinutes(minutes: 5), pending: creating);
        var (path, refusal) = await creating.WaitAsync(cancellationToken: limit.Token);
        Assert.Null(@object: path);
        Assert.StartsWith(actualString: refusal, expectedStartString: "git worktree add timed out after 5 minutes. No branch was created. No temporary worktree remains.");
        Assert.Equal(before, checkout.Git("worktree", "list", "--porcelain"));
        Assert.Empty(value: checkout.Git("branch", "--list", "trial"));
        Assert.Empty(collection: Directory.EnumerateFileSystemEntries(path: Path.Combine(path1: checkout.Root, path2: ".claude", path3: "worktrees")));
        Assert.True(condition: Directory.Exists(path: other));

        checkout.Git("config", "--unset", "filter.stall.smudge");
        var retry = await AgentWorktree.CreateAsync(baseRef: baseline, cancellationToken: token, checkout: checkout.Root, name: "trial");

        Assert.Null(@object: retry.Refusal);
        // Setup installed a junction/symlink. The scratch directory's teardown refuses links.
        Directory.Delete(path: Path.Combine(path1: retry.Path!, path2: ".agents", path3: "skills"));
        Assert.Equal(Path.Combine(path1: checkout.Root, path2: ".claude", path3: "worktrees", path4: "trial"), retry.Path);
        Assert.Equal(baseline, checkout.Git("-C", retry.Path!, "rev-parse", "HEAD").Trim());
        Assert.Equal("trial", checkout.Git("-C", retry.Path!, "branch", "--show-current").Trim());
    }
}
