using Xunit;

namespace Puck.Cli.Agents.Tests;

public sealed class TurnBoundaryLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static AgentRuns Open(ScratchStore scratch) => new(store: scratch.Store, clock: TimeProvider.System, launcher: new StandInLauncher(store: scratch.Store));

    [Fact]
    public void A_resumed_task_notification_is_not_the_requested_turn() {
        var reading = AgentCli.Claude.Read(lines: [
            """{"type":"system","subtype":"task_notification"}""",
            """{"type":"system","subtype":"init"}""",
            """{"type":"result","subtype":"success","is_error":false,"num_turns":0,"stop_reason":null}""",
        ]);

        Assert.False(condition: reading.Finished);
        Assert.False(condition: reading.Succeeded);
        Assert.True(condition: AgentCli.Claude.Fold(line: """{"type":"result","subtype":"success","is_error":false,"num_turns":1}""", reading: reading).Succeeded);
    }
    [Fact]
    public async Task A_killed_CLI_cannot_succeed_on_an_earlier_result() {
        using var scratch = new ScratchStore();

        scratch.Claim(id: "lane", turn: 1);
        scratch.Events(cli: "claude", id: "lane", stream: "first", turn: 1);
        scratch.End(id: "lane", turn: 1, reason: AgentEndReason.Exited, exitCode: -1, detail: "linger deadline");
        var status = await Open(scratch: scratch).StatusAsync(id: "lane", cancellationToken: Token);

        Assert.Equal(expected: AgentRunState.Failed, actual: status!.State);
        Assert.Contains(expectedSubstring: "linger deadline", actualString: status.Error);
    }

    private sealed class LateLauncher(AgentRunStore store) : IAgentLauncher {
        public bool Installed(AgentCli cli) => true;
        public async Task LaunchAsync(AgentRunRecord run, int turn) {
            // The launcher last saw no log. Before its exception is handled the supervisor
            // opens it, sees no end, publishes a heartbeat and proceeds to its CLI.
            await new StandInLauncher(store: store).LaunchAsync(run: run, turn: turn);
            throw new IOException(message: "late supervisor");
        }
    }

    [Fact]
    public async Task A_launcher_timeout_cannot_disown_a_supervisor_that_already_took_the_turn() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(store: scratch.Store, clock: TimeProvider.System, launcher: new LateLauncher(store: scratch.Store));
        var answer = await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Worktree: scratch.Worktree, Prompt: "go", Id: "late"), cancellationToken: Token);

        Assert.Null(@object: scratch.Store.End(id: "late", turn: 1));
        Assert.Equal(expected: AgentRunState.Running, actual: StandInLauncher.Status(answer: answer).State);
    }
    [InlineData("claude")]
    [InlineData("agy")]
    [InlineData("codex")]
    [Theory]
    public async Task First_input_carries_the_environment_and_handoff_and_a_running_turn_takes_mail(string cli) {
        using var scratch = new ScratchStore();
        var runs = Open(scratch: scratch);
        var status = StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: cli, Worktree: scratch.Worktree, Prompt: "go", Id: "lane"), cancellationToken: Token));
        var prompt = File.ReadAllText(path: status.Files!.Prompt);
        var input = status.Cli.TurnInput(prompt: prompt);

        Assert.Contains(actualString: input, expectedSubstring: "Your environment");
        Assert.Contains(actualString: input, expectedSubstring: "Hand-off");
        Assert.Contains(actualString: input, expectedSubstring: "go");
        var sent = StandInLauncher.Status(answer: await runs.SendAsync(id: "lane", prompt: "change direction", cancellationToken: Token));

        Assert.Equal(expected: 1, actual: sent.Turn);
        Assert.Contains(expectedSubstring: "queued", actualString: sent.Activity);
    }
    [Fact]
    public async Task A_stop_then_send_keeps_the_whole_plan() {
        using var scratch = new ScratchStore();
        var runs = Open(scratch: scratch);

        scratch.Claim(id: "lane", turn: 1);
        scratch.Events(cli: "claude", id: "lane", stream: "first", turn: 1);
        StandInLauncher.Status(answer: await runs.RelayAsync(id: "lane", request: new AgentRelayRequest(Cli: "agy", Id: "next", Then: [new AgentLegSpec(Cli: AgentCli.Codex)]), cancellationToken: Token));
        StandInLauncher.Status(answer: await runs.StopAsync(id: "lane", cancellationToken: Token));
        var resumed = StandInLauncher.Status(answer: await runs.SendAsync(id: "lane", prompt: "correct it", cancellationToken: Token));

        Assert.Equal(expected: "next", actual: resumed.Relay?.Next?.Id);
        StandInLauncher.End(store: scratch.Store, id: "lane");
        StandInLauncher.Status(answer: (await runs.SettleAsync(id: "lane", cancellationToken: Token))!);
        Assert.Equal(expected: AgentCli.Codex, actual: scratch.Store.Relay(id: "next")?.Cli);
    }
    [Fact]
    public async Task An_unchanged_leg_needs_explicit_current_evidence_to_converge() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var runs = Open(scratch: scratch);

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "base");
        StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "go"), cancellationToken: Token));
        StandInLauncher.End(store: scratch.Store, id: "one");
        StandInLauncher.Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "agy", Id: "next", Then: [new AgentLegSpec(Cli: AgentCli.Codex)]), cancellationToken: Token));
        StandInLauncher.End(store: scratch.Store, id: "next");
        var following = await runs.SettleAsync(id: "next", cancellationToken: Token);

        Assert.NotNull(@object: following);
        Assert.False(condition: following.Status!.Relay!.Converged);
    }
    [InlineData("claude", "--input-format", "stream-json")]
    [InlineData("codex", "app-server", "--listen")]
    [Theory]
    public void Steerable_transports_are_opened(string cli, string option, string value) {
        var args = AgentStreams.Cli(cli: cli).TurnArguments(launch: new AgentTurnLaunch(Effort: null, Extra: [], MainCheckout: Environment.CurrentDirectory, Model: null, Session: null, Worktree: ".")).ToList();

        Assert.Contains(collection: args, expected: option);
        Assert.Equal(expected: value, actual: args[(args.IndexOf(item: option) + 1)]);
    }
    [Fact]
    public async Task Later_legs_take_the_corrected_goal_and_reread_the_checkout_guidance() {
        using var scratch = new ScratchStore();
        var runs = Open(scratch: scratch);
        var guidance = Path.Combine(path1: Directory.CreateDirectory(path: Path.Combine(path1: scratch.Worktree, path2: ".agents")).FullName, path2: "working-terms.md");

        File.WriteAllText(contents: "earlier guidance", path: guidance);
        StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Worktree: scratch.Worktree, Id: "one", Prompt: "obsolete goal", Constraints: "old rule"), cancellationToken: Token));
        StandInLauncher.End(store: scratch.Store, id: "one");
        StandInLauncher.Status(answer: await runs.SendAsync(id: "one", prompt: "continue", goal: "fixed goal", constraints: "new rule", cancellationToken: Token));
        File.WriteAllText(contents: "latest guidance", path: guidance);
        StandInLauncher.End(store: scratch.Store, id: "one");
        StandInLauncher.Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two"), cancellationToken: Token));
        var input = AgentCli.Codex.TurnInput(prompt: File.ReadAllText(path: scratch.Store.PromptOf(id: "two", turn: 1)));

        Assert.Contains(actualString: input, expectedSubstring: "fixed goal");
        Assert.Contains(actualString: input, expectedSubstring: "latest guidance");
        Assert.Contains(actualString: input, expectedSubstring: "new rule");
        Assert.DoesNotContain(actualString: input, expectedSubstring: "obsolete goal");
        Assert.DoesNotContain(actualString: input, expectedSubstring: "earlier guidance");
        Assert.DoesNotContain(actualString: input, expectedSubstring: "old rule");
    }
    // A check-retry restating the goal sent Codex back to the start of its plan (l2-steer-codex re-ran the goal's 90-second
    // wait instead of committing). A continued session already holds the goal, guidance and hand-off format.
    [Fact]
    public async Task A_continued_session_gets_the_message_and_only_corrections_it_has_not_seen() {
        using var scratch = new ScratchStore();
        var runs = Open(scratch: scratch);

        StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Worktree: scratch.Worktree, Id: "one", Prompt: "original goal", Constraints: "first rule"), cancellationToken: Token));
        StandInLauncher.End(store: scratch.Store, id: "one");
        StandInLauncher.Status(answer: await runs.SendAsync(id: "one", prompt: "continue", cancellationToken: Token));
        var continued = File.ReadAllText(path: scratch.Store.PromptOf(id: "one", turn: 2));

        Assert.StartsWith(actualString: continued, expectedStartString: "continue");
        Assert.DoesNotContain(actualString: continued, expectedSubstring: "original goal");
        Assert.DoesNotContain(actualString: continued, expectedSubstring: "first rule");
        Assert.DoesNotContain(actualString: continued, expectedSubstring: "Your environment");
        Assert.DoesNotContain(actualString: continued, expectedSubstring: "Hand-off");
        StandInLauncher.End(store: scratch.Store, id: "one");
        StandInLauncher.Status(answer: await runs.SendAsync(id: "one", prompt: "again", goal: "corrected goal", cancellationToken: Token));
        var corrected = File.ReadAllText(path: scratch.Store.PromptOf(id: "one", turn: 3));

        Assert.Contains(actualString: corrected, expectedSubstring: "corrected goal");
        Assert.DoesNotContain(actualString: corrected, expectedSubstring: "first rule");
        StandInLauncher.End(store: scratch.Store, id: "one");
        StandInLauncher.Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two"), cancellationToken: Token));
        var leg = File.ReadAllText(path: scratch.Store.PromptOf(id: "two", turn: 1));

        Assert.Contains(actualString: leg, expectedSubstring: "corrected goal");
        Assert.Contains(actualString: leg, expectedSubstring: "first rule");
        Assert.Contains(actualString: leg, expectedSubstring: "Hand-off");
    }
    // send answers "queued for the next turn when this one ends"; a stop or failure must not turn that into silence.
    [InlineData(AgentEndReason.Stopped)]
    [InlineData(AgentEndReason.Exited)]
    [Theory]
    public async Task A_message_queued_for_a_turn_that_did_not_take_it_reaches_the_next_turn(AgentEndReason reason) {
        using var scratch = new ScratchStore();
        var runs = Open(scratch: scratch);

        StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "agy", Worktree: scratch.Worktree, Id: "one", Prompt: "goal"), cancellationToken: Token));
        scratch.Events(cli: "agy", id: "one", stream: "first", turn: 1);
        Assert.Contains(expectedSubstring: "queued", actualString: StandInLauncher.Status(answer: await runs.SendAsync(id: "one", prompt: "queued correction", cancellationToken: Token)).Activity);
        if (reason == AgentEndReason.Stopped) {
            StandInLauncher.Status(answer: await runs.StopAsync(id: "one", cancellationToken: Token));
        } else {
            scratch.End(id: "one", turn: 1, reason: reason, exitCode: 1);
        }
        StandInLauncher.Status(answer: await runs.SendAsync(id: "one", prompt: "later message", cancellationToken: Token));
        var next = File.ReadAllText(path: scratch.Store.PromptOf(id: "one", turn: 2));

        Assert.Contains(actualString: next, expectedSubstring: "queued correction");
        Assert.Contains(actualString: next, expectedSubstring: "later message");
        StandInLauncher.End(store: scratch.Store, id: "one");
        StandInLauncher.Status(answer: await runs.SendAsync(id: "one", prompt: "third", cancellationToken: Token));
        Assert.DoesNotContain(actualString: File.ReadAllText(path: scratch.Store.PromptOf(id: "one", turn: 3)), expectedSubstring: "queued correction");
    }
    [Fact]
    public async Task Evidence_covers_named_obligations_only_on_the_clean_revision_tested() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var runs = Open(scratch: scratch);

        checkout.Write(name: "file", text: "before");
        var head = checkout.Commit(message: "base");
        var request = new AgentStartRequest(Cli: "claude", Id: "lane", Prompt: "go", Worktree: checkout.Root, Obligations: ["a", "b", "c", "d", "e"]);

        StandInLauncher.Status(answer: await runs.StartAsync(request: request, cancellationToken: Token));
        var message = $"PUCK a passed {head} parser test\nPUCK b blocked no device\nPUCK c failed fixture\nPUCK d passed stale test\nPUCK converged";
        var reading = AgentTurnReading.Empty with { Finished = true, Succeeded = true, Message = message };

        scratch.Beat(id: "lane", turn: 1, at: DateTimeOffset.UtcNow, reading: reading);
        scratch.End(id: "lane", turn: 1, reason: AgentEndReason.Exited, exitCode: 0, endCommit: head);
        var status = await runs.StatusAsync(id: "lane", cancellationToken: Token);

        Assert.Equal(expected: ["passed", "blocked", "failed", "unverified", "unverified"], actual: status!.Obligations!.Select(selector: static row => row.State));
        checkout.Write(name: "file", text: "later");
        Assert.Equal(expected: "unverified", actual: (await runs.StatusAsync(id: "lane", cancellationToken: Token))!.Obligations![0].State);
        checkout.Commit(message: "next");
        Assert.Equal(expected: "unverified", actual: (await runs.StatusAsync(id: "lane", cancellationToken: Token))!.Obligations![0].State);
    }
    [Fact]
    public void Outcomes_have_distinct_exit_codes() {
        string[] reasons = ["ended", "converged", "max-legs", "stopped", "checks-failed", "failed"];
        var exits = reasons.Select(selector: reason => new AgentRelayResult(Id: "one", Reason: reason, Legs: ["one"], State: AgentRunState.Succeeded).ExitCode);

        Assert.Equal(expected: reasons.Length, actual: exits.Distinct().Count());
    }
    [Fact]
    public void Goal_and_constraints_are_independent_of_the_message() {
        var root = SuiteRoot.Create();

        Assert.Empty(collection: CliRoot.UsageErrors(result: root.Parse(args: ["agents", "start", "--cli", "claude", "--prompt", "go", "--obligation", "A", "--constraints", "local"])));
        Assert.Empty(collection: CliRoot.UsageErrors(result: root.Parse(args: ["agents", "send", "lane", "--prompt", "go", "--goal", "new", "--constraints", "other"])));
    }
    [Fact]
    public void Every_worktree_can_push_a_branch_and_none_can_push_main() {
        using var checkout = new GitScratchCheckout();

        Assert.True(condition: CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root));
        var hooks = Path.Combine(path1: root!, path2: ".githooks");

        checkout.Write(name: "file", text: "ok");
        checkout.Commit(message: "base");
        checkout.Git("config", "core.hooksPath", hooks);
        var tree = Path.Combine(path1: checkout.Root, path2: ".claude/worktrees/agent");

        checkout.Git("worktree", "add", "-b", "agent", tree);
        var ordinary = Path.Combine(path1: checkout.Root, path2: "other");

        checkout.Git("worktree", "add", "-b", "ordinary", ordinary);
        var remote = Path.Combine(path1: checkout.Root, path2: "../remote");

        checkout.Git("init", "--quiet", "--bare", remote);
        checkout.Git("remote", "add", "origin", remote);
        foreach (var path in new[] { checkout.Root, ordinary, tree }) {
            var branch = CliGit.Run(repository: path, arguments: ["push", "origin", "HEAD:refs/heads/topic"]);
            var main = CliGit.Run(repository: path, arguments: ["push", "origin", "HEAD:refs/heads/main"]);

            Assert.Equal(expected: 0, actual: branch.ExitCode);
            Assert.Equal(expected: 1, actual: main.ExitCode);
            Assert.Contains(expectedSubstring: "main", actualString: main.Stderr);
        }
    }
    // There is no commit hook: every push from this machine goes through pre-push, which refuses a trailer in any commit
    // the remote does not have yet, however it was made.
    [Fact]
    public void A_trailer_is_refused_at_the_push_in_every_commit_the_remote_lacks() {
        using var checkout = new GitScratchCheckout();

        Assert.True(condition: CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root));
        var remote = Path.Combine(path1: checkout.Root, path2: "../remote");

        checkout.Git("init", "--quiet", "--bare", remote);
        checkout.Git("remote", "add", "origin", remote);
        checkout.Git("config", "user.name", "law");
        checkout.Git("config", "user.email", "law@example.invalid");
        checkout.Git("config", "commit.gpgsign", "false");
        // History the remote already has can hold trailers from before the rule.
        checkout.Write(name: "file", text: "old");
        _ = checkout.Commit(message: "Old\n\nCo-Authored-By: A <a@example.invalid>");
        checkout.Git("push", "--quiet", "origin", "HEAD:refs/heads/topic");
        checkout.Git("config", "core.hooksPath", Path.Combine(path1: root!, path2: ".githooks"));
        // An agent commits in its linked worktree, and the lead merges the branch.
        var tree = Path.Combine(path1: checkout.Root, path2: ".claude/worktrees/agent");

        checkout.Git("worktree", "add", "-b", "agent", tree);
        foreach (var line in new[] { "Co-Authored-By: A <a@example.invalid>", " \tcO-AuTHored-bY \t= author", "CO-AUTHORED-BY:", "\v\fCo-authored-by =x" }) {
            checkout.Git("-C", tree, "commit", "--quiet", "--allow-empty", "-m", $"Trailed\n\n{line}\nMore text");
            checkout.Git("-C", tree, "commit", "--quiet", "--allow-empty", "-m", "Later");
            checkout.Git("merge", "--quiet", "--no-ff", "-m", "Land", "agent");
            // By name, by address and as a tag: the remote keeps what it had.
            foreach (var (to, target) in new[] { ("origin", "refs/heads/topic"), (remote, "refs/heads/other"), ("origin", "refs/tags/v1") }) {
                var refused = CliGit.Run(repository: checkout.Root, arguments: ["push", to, $"HEAD:{target}"]);

                Assert.Equal(expected: 1, actual: refused.ExitCode);
                Assert.Contains(expectedSubstring: "Co-Authored-By trailers are not allowed", actualString: refused.Stderr);
                Assert.Contains(expectedSubstring: "Trailed", actualString: refused.Stderr);
                Assert.DoesNotContain(expectedSubstring: "Old", actualString: refused.Stderr);
            }
            checkout.Git("reset", "--quiet", "--hard", "HEAD^1");
            checkout.Git("-C", tree, "reset", "--quiet", "--hard", "HEAD~2");
        }
        Assert.Equal(expected: "refs/heads/topic", actual: checkout.Git("-C", remote, "for-each-ref", "--format=%(refname)").Trim());
        checkout.Git("commit", "--quiet", "--allow-empty", "-m", "Mention Co-Authored-By: in prose\n\nCo-Authored-Byline: allowed");
        checkout.Git("push", "--quiet", "origin", "HEAD:refs/heads/topic");
        checkout.Git("push", "--quiet", remote, "HEAD:refs/heads/other");
        checkout.Git("push", "--quiet", remote, "--delete", "other");
        Assert.Equal(expected: checkout.Git("rev-parse", "HEAD"), actual: checkout.Git("-C", remote, "rev-parse", "topic"));
    }
}
