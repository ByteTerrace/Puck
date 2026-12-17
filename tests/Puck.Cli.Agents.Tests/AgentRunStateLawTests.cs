using System.Diagnostics;
using System.Text.Json.Nodes;

using Puck.Testing;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="AgentRuns"/> derives a run's state from its store and its processes alone:
/// running while its heartbeat is fresh, its supervisor lives (the very process its record names) or its
/// launch is under way, lost when it is gone with no end recorded, succeeded only when the CLI exited and its own
/// end-of-turn event reported success, failed otherwise (with the CLI's error, or its exit and standard-error tail, or why
/// its supervisor never started), and stopped or timed-out as recorded whatever the stream says. A turn is continued only
/// once it has ended and only in a session the CLI reported. These laws start no CLI and no supervisor, and never stop a
/// running turn: a running turn here is this test process.</summary>
public sealed class AgentRunStateLawTests {
    private sealed class OffsetClock(TimeSpan offset) : TimeProvider {
        public override DateTimeOffset GetUtcNow() => (DateTimeOffset.UtcNow + offset);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static (int Id, long Ticks) Self() {
        using var self = Process.GetCurrentProcess();

        return (self.Id, self.StartTime.ToUniversalTime().Ticks);
    }
    // A process that has exited: its id and start time as its launcher recorded them.
    private static (int Id, long Ticks) Exited() {
        using var process = Process.Start(startInfo: new ProcessStartInfo(fileName: "git", arguments: "--version") { RedirectStandardOutput = true, UseShellExecute = false })!;
        var recorded = (process.Id, process.StartTime.ToUniversalTime().Ticks);

        _ = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return recorded;
    }
    // A run whose turns 1..turn are launched (prompt and launch record written), the last by supervisor.
    private static void Launch(ScratchStore scratch, string id, int turn, (int Id, long Ticks) supervisor, string cli = "claude", string? session = null) {
        var store = scratch.Store;

        if (store.Run(id: id) is null) { Assert.True(condition: store.TryCreate(run: scratch.Run(cli: cli, id: id))); }
        File.WriteAllText(path: store.PromptOf(id: id, turn: turn), contents: $"turn {turn}");
        Assert.True(condition: store.TryWriteTurn(id: id, turn: new AgentTurnRecord(CreatedUtc: DateTimeOffset.UtcNow, Detached: true, Session: session, SupervisorId: supervisor.Id, SupervisorStartTicks: supervisor.Ticks, TimeoutMinutes: null, Turn: turn)));
    }
    private static void End(AgentRunStore store, string id, int turn, string reason, int? exitCode = null, string? detail = null) =>
        Assert.True(condition: store.TryWriteEnd(end: new AgentEndRecord(Detail: detail, EndedUtc: DateTimeOffset.UtcNow, ExitCode: exitCode, Reason: reason), id: id, turn: turn));
    private static async Task<JsonObject> StatusAsync(AgentRuns runs, string id) {
        var status = await runs.StatusAsync(cancellationToken: Token, id: id);

        Assert.NotNull(@object: status);
        return status;
    }
    private static string? Field(JsonObject status, string name) => status[name]?.GetValue<string>();

    [Fact]
    public async Task A_turn_whose_supervisor_lives_is_running() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Launch(scratch: scratch, id: "lane", supervisor: Self(), turn: 1);
        File.WriteAllText(path: scratch.Store.EventsOf(id: "lane", turn: 1), contents: string.Concat(values: AgentStreams.Lines(cli: "claude", name: "first")[..5].Select(selector: static line => (line + "\n"))));
        var status = await StatusAsync(runs: runs, id: "lane");

        Assert.Equal(expected: "running", actual: Field(status: status, name: "state"));
        Assert.Equal(expected: AgentStreams.ClaudeSession, actual: Field(status: status, name: "session"));
        Assert.Null(@object: status["error"]);
        Assert.Single(collection: await runs.ListAsync(cancellationToken: Token, running: true));
    }
    [Fact]
    public async Task Only_a_fresh_heartbeat_keeps_a_turn_running_without_a_visible_supervisor() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store);

        Launch(scratch: scratch, id: "lane", supervisor: Exited(), turn: 1);
        store.Beat(id: "lane", turn: 1, at: DateTimeOffset.UtcNow);
        Assert.Equal("running", Field(status: await StatusAsync(runs: runs, id: "lane"), name: "state"));
        Assert.Single(await runs.ListAsync(cancellationToken: Token, running: true));

        var later = new AgentRuns(clock: new OffsetClock(offset: (3 * AgentSupervisor.Heartbeat)), store: store);

        Assert.Equal("lost", Field(status: await StatusAsync(runs: later, id: "lane"), name: "state"));
        Assert.Empty(await later.ListAsync(cancellationToken: Token, running: true));
    }
    [Fact]
    public async Task Quiet_time_tracks_the_latest_event_independently_of_the_heartbeat_and_never_ends_a_turn() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Launch(scratch: scratch, id: "lane", supervisor: (int.MaxValue, 0), turn: 1);
        var launch = store.Turn(id: "lane", turn: 1)!;
        var clock = new VirtualClock(start: launch.CreatedUtc);
        var runs = new AgentRuns(clock: clock, store: store);
        var events = store.EventsOf(id: "lane", turn: 1);

        Assert.Null(launch.TimeoutMinutes);
        clock.Advance(by: TimeSpan.FromHours(hours: 24));
        store.Beat(id: "lane", turn: 1, at: clock.GetUtcNow());
        File.SetLastWriteTimeUtc(path: store.HeartbeatOf(id: "lane", turn: 1), lastWriteTimeUtc: clock.GetUtcNow().UtcDateTime);
        var quiet = Assert.Single(await runs.ListAsync(cancellationToken: Token, running: true));

        Assert.Equal(1440, quiet["quietMinutes"]!.GetValue<double>());
        Assert.Contains("quiet 1440 min", AgentRuns.Describe(status: quiet));
        File.WriteAllText(path: events, contents: AgentStreams.Text(cli: "claude", name: "first"));
        File.SetLastWriteTimeUtc(path: events, lastWriteTimeUtc: clock.GetUtcNow().UtcDateTime.AddSeconds(value: -19));
        var recent = await StatusAsync(runs: runs, id: "lane");

        Assert.Equal(0.3, recent["quietMinutes"]!.GetValue<double>());
        Assert.DoesNotContain("quiet ", AgentRuns.Describe(status: recent));
        End(store: store, id: "lane", turn: 1, reason: "exited", exitCode: 0);
        Assert.Null((await StatusAsync(runs: runs, id: "lane"))["quietMinutes"]);
    }
    [Fact]
    public async Task A_turn_whose_supervisor_is_gone_with_no_end_is_lost() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Launch(scratch: scratch, id: "lane", supervisor: Exited(), turn: 1);
        var status = await StatusAsync(runs: runs, id: "lane");

        Assert.Equal(expected: "lost", actual: Field(status: status, name: "state"));
        Assert.Contains(expectedSubstring: "supervisor is gone", actualString: Field(status: status, name: "error"), comparisonType: StringComparison.Ordinal);
        Assert.Empty(collection: await runs.ListAsync(cancellationToken: Token, running: true));
    }
    // A later process that reuses the supervisor's id is not the supervisor: its start time tells them apart.
    [Fact]
    public async Task A_process_reusing_the_supervisors_id_does_not_keep_the_turn_running() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);
        var (self, ticks) = Self();

        Launch(scratch: scratch, id: "lane", supervisor: (self, (ticks - TimeSpan.TicksPerSecond)), turn: 1);
        Assert.Equal(expected: "lost", actual: Field(status: await StatusAsync(runs: runs, id: "lane"), name: "state"));
    }
    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("agy")]
    public async Task A_turn_that_exited_after_its_CLI_reported_success_succeeded(string cli) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);
        var reading = AgentStreams.Cli(cli: cli).Read(lines: AgentStreams.Lines(cli: cli, name: "first"));

        Launch(cli: cli, id: "lane", scratch: scratch, supervisor: Exited(), turn: 1);
        File.WriteAllText(path: scratch.Store.EventsOf(id: "lane", turn: 1), contents: AgentStreams.Text(cli: cli, name: "first"));
        End(exitCode: 0, id: "lane", reason: "exited", store: scratch.Store, turn: 1);
        var status = await StatusAsync(runs: runs, id: "lane");

        Assert.Equal(expected: "succeeded", actual: Field(status: status, name: "state"));
        Assert.Equal(expected: reading.Session, actual: Field(status: status, name: "session"));
        Assert.Equal(expected: reading.Message, actual: Field(status: status, name: "message"));
        Assert.Null(@object: status["error"]);
        Assert.Equal(expected: 0, actual: status["exitCode"]?.GetValue<int>());
    }
    // Exiting 0 is not success: a CLI that ends without its end-of-turn event failed, and its standard error's tail says
    // what it last complained of.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_turn_that_exited_without_its_end_of_turn_event_failed_with_its_stderr_tail(int exitCode) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Launch(scratch: scratch, id: "lane", supervisor: Exited(), turn: 1);
        File.WriteAllText(path: scratch.Store.EventsOf(id: "lane", turn: 1), contents: string.Concat(values: AgentStreams.Lines(cli: "claude", name: "first")[..^1].Select(selector: static line => (line + "\n"))));
        File.WriteAllText(path: scratch.Store.ErrorsOf(id: "lane", turn: 1), contents: "starting\nfirst complaint\r\n\nsecond complaint\nthird complaint\n");
        End(exitCode: exitCode, id: "lane", reason: "exited", store: scratch.Store, turn: 1);
        var status = await StatusAsync(runs: runs, id: "lane");

        Assert.Equal(expected: "failed", actual: Field(status: status, name: "state"));
        Assert.Equal(expected: $"claude exited {exitCode} without ending its turn: first complaint | second complaint | third complaint", actual: Field(status: status, name: "error"));
    }
    [Fact]
    public async Task A_turn_that_exited_with_no_stderr_failed_and_says_so_plainly() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Launch(scratch: scratch, id: "lane", supervisor: Exited(), turn: 1);
        End(exitCode: 3, id: "lane", reason: "exited", store: scratch.Store, turn: 1);
        Assert.Equal(expected: "claude exited 3 without ending its turn.", actual: Field(status: await StatusAsync(runs: runs, id: "lane"), name: "error"));
    }
    [Theory]
    [InlineData("claude", "api_error: ")]
    [InlineData("codex", "The 'no-such-model-puck' model")]
    [InlineData("agy", "ERROR: ")]
    public async Task A_turn_whose_CLI_reported_failure_failed_with_the_CLIs_error(string cli, string error) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Launch(cli: cli, id: "lane", scratch: scratch, supervisor: Exited(), turn: 1);
        File.WriteAllText(path: scratch.Store.EventsOf(id: "lane", turn: 1), contents: AgentStreams.Text(cli: cli, name: "failed"));
        File.WriteAllText(path: scratch.Store.ErrorsOf(id: "lane", turn: 1), contents: "the stderr is not the error when the stream has one\n");
        End(exitCode: 1, id: "lane", reason: "exited", store: scratch.Store, turn: 1);
        var status = await StatusAsync(runs: runs, id: "lane");

        Assert.Equal(expected: "failed", actual: Field(status: status, name: "state"));
        Assert.StartsWith(expectedStartString: error, actualString: Field(status: status, name: "error"), comparisonType: StringComparison.Ordinal);
    }
    // Claude Code's stopped smoke turn had already reported success when `stop` ended it (it was holding a background
    // task open): the recorded stop outranks the stream.
    [Fact]
    public async Task A_stopped_turn_is_stopped_whatever_its_stream_reported() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Assert.True(condition: AgentCli.Claude.Read(lines: AgentStreams.Lines(cli: "claude", name: "stopped")).Succeeded);
        Launch(scratch: scratch, id: "lane", supervisor: Exited(), turn: 1);
        File.WriteAllText(path: scratch.Store.EventsOf(id: "lane", turn: 1), contents: AgentStreams.Text(cli: "claude", name: "stopped"));
        End(detail: "stopped by puck agents stop", id: "lane", reason: "stopped", store: scratch.Store, turn: 1);
        Assert.Equal(expected: "stopped", actual: Field(status: await StatusAsync(runs: runs, id: "lane"), name: "state"));
    }
    [Fact]
    public async Task A_timed_out_turn_is_timed_out() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Launch(scratch: scratch, id: "lane", supervisor: Exited(), turn: 1);
        File.WriteAllText(path: scratch.Store.EventsOf(id: "lane", turn: 1), contents: AgentStreams.Text(cli: "claude", name: "stopped"));
        End(detail: "stopped after 1 minutes", exitCode: -1, id: "lane", reason: "timed-out", store: scratch.Store, turn: 1);
        Assert.Equal(expected: "timed-out", actual: Field(status: await StatusAsync(runs: runs, id: "lane"), name: "state"));
    }
    // A supervisor that never started leaves the turn's prompt and an end record but no launch record: the turn is the
    // run's latest, failed, and says why.
    [Fact]
    public async Task A_turn_whose_supervisor_never_started_failed_and_says_why() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store);

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        File.WriteAllText(path: store.PromptOf(id: "lane", turn: 1), contents: "turn 1");
        End(detail: "the supervisor did not start: access is denied", id: "lane", reason: "not-started", store: store, turn: 1);
        var status = await StatusAsync(runs: runs, id: "lane");

        Assert.Equal(expected: 1, actual: status["turn"]?.GetValue<int>());
        Assert.Equal(expected: "failed", actual: Field(status: status, name: "state"));
        Assert.Equal(expected: "the supervisor did not start: access is denied", actual: Field(status: status, name: "error"));
        var brief = Assert.Single(await runs.ListAsync(running: false, cancellationToken: Token));

        Assert.Equal("failed", Field(status: brief, name: "state"));
        Assert.Equal(Field(status: status, name: "error"), Field(status: brief, name: "error"));
        Assert.Equal(1, brief["turn"]!.GetValue<int>());
        Assert.False(brief.ContainsKey("files"));
    }
    // Between the prompt and the launch record a turn is being launched: running, so no second launcher takes the turn
    // and no waiter gives up on it; a launcher that never finished leaves it lost once no launch could still be going.
    [Fact]
    public async Task A_turn_being_launched_is_running_until_no_launch_could_still_be_going() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        File.WriteAllText(path: store.PromptOf(id: "lane", turn: 1), contents: "turn 1");
        Assert.Equal(expected: "running", actual: Field(status: await StatusAsync(runs: new AgentRuns(clock: TimeProvider.System, store: store), id: "lane"), name: "state"));
        var later = await StatusAsync(runs: new AgentRuns(clock: new OffsetClock(offset: TimeSpan.FromMinutes(minutes: 10)), store: store), id: "lane");

        Assert.Equal(expected: "lost", actual: Field(status: later, name: "state"));
        Assert.Contains(expectedSubstring: "never recorded a supervisor", actualString: Field(status: later, name: "error"), comparisonType: StringComparison.Ordinal);
    }
    [Fact]
    public async Task Send_is_refused_while_the_last_turn_runs() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store);

        Launch(scratch: scratch, id: "lane", supervisor: Exited(), turn: 1);
        File.WriteAllText(path: store.EventsOf(id: "lane", turn: 1), contents: AgentStreams.Text(cli: "claude", name: "first"));
        End(exitCode: 0, id: "lane", reason: "exited", store: store, turn: 1);
        Launch(scratch: scratch, id: "lane", session: AgentStreams.ClaudeSession, supervisor: Self(), turn: 2);
        var answer = await runs.SendAsync(cancellationToken: Token, id: "lane", prompt: "a third turn");

        Assert.Null(@object: answer.Status);
        Assert.Equal(expected: "turn 2 of lane is still running; wait for it or stop it first.", actual: answer.Refusal);
        Assert.False(condition: File.Exists(path: store.PromptOf(id: "lane", turn: 3)));
    }
    // Antigravity's failed turn named the conversation "": there is no session to continue, so send refuses rather than
    // continue `--conversation ""`.
    [Theory]
    [InlineData("agy", "failed")]
    [InlineData("claude", null)]
    public async Task Send_is_refused_when_no_turn_reported_a_session(string cli, string? stream) {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store);

        Launch(cli: cli, id: "lane", scratch: scratch, supervisor: Exited(), turn: 1);
        if (stream is not null) { File.WriteAllText(path: store.EventsOf(id: "lane", turn: 1), contents: AgentStreams.Text(cli: cli, name: stream)); }
        End(exitCode: 1, id: "lane", reason: "exited", store: store, turn: 1);
        var answer = await runs.SendAsync(cancellationToken: Token, id: "lane", prompt: "try again");

        Assert.Null(@object: answer.Status);
        Assert.Equal(expected: "lane never reported a session to continue; start a new run instead.", actual: answer.Refusal);
        Assert.False(condition: File.Exists(path: store.PromptOf(id: "lane", turn: 2)));
    }
    [Fact]
    public async Task Every_operation_refuses_a_run_that_does_not_exist() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Assert.Null(@object: await runs.StatusAsync(cancellationToken: Token, id: "nobody"));
        Assert.Equal(expected: "no run is named nobody.", actual: (await runs.SendAsync(cancellationToken: Token, id: "nobody", prompt: "hello")).Refusal);
        Assert.Equal(expected: "no run is named nobody.", actual: (await runs.WaitAsync(cancellationToken: Token, id: "nobody", timeout: TimeSpan.Zero)).Refusal);
        Assert.Equal(expected: "no run is named nobody.", actual: (await runs.StopAsync(id: "nobody")).Refusal);
        Assert.Equal("no run is named nobody.", (await runs.RelayAsync(id: "nobody", request: new AgentRelayRequest(Cli: "codex"), cancellationToken: Token)).Refusal);
    }
    [Fact]
    public async Task An_unknown_CLI_is_omitted_from_the_list_and_cannot_be_waited_on_or_stopped() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Launch(scratch: scratch, id: "other", cli: "unknown", supervisor: Exited(), turn: 1);
        Assert.Empty(await runs.ListAsync(running: false, cancellationToken: Token));
        Assert.NotNull((await runs.WaitAsync(id: "other", timeout: TimeSpan.Zero, cancellationToken: Token)).Refusal);
        Assert.NotNull((await runs.StopAsync(id: "other")).Refusal);
    }
    // A run record with no turn is a first launch writing its prompt, or one that never did.
    [Fact]
    public async Task A_run_with_no_turn_is_running_while_its_launch_could_be_under_way_then_lost() {
        using var scratch = new ScratchStore();

        Assert.True(condition: scratch.Store.TryCreate(run: scratch.Run(id: "lane")));
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);
        var status = Assert.Single(await runs.ListAsync(running: true, cancellationToken: Token));

        Assert.Equal(expected: 0, actual: status["turn"]?.GetValue<int>());
        Assert.Equal(expected: "running", actual: Field(status: status, name: "state"));
        Assert.NotNull((await runs.WaitAsync(id: "lane", timeout: TimeSpan.Zero, cancellationToken: Token)).Refusal);
        Assert.NotNull((await runs.StopAsync(id: "lane")).Refusal);
        Assert.Equal(expected: "lost", actual: Field(status: await StatusAsync(runs: new AgentRuns(clock: new OffsetClock(offset: TimeSpan.FromMinutes(minutes: 10)), store: scratch.Store), id: "lane"), name: "state"));
    }
    // A launcher ended after starting the supervisor records no launch, but the supervisor recorded the agent it started:
    // the turn runs while that agent lives, however long after the prompt.
    [Fact]
    public async Task A_turn_whose_launcher_ended_after_starting_it_runs_while_its_agent_lives() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var later = new AgentRuns(clock: new OffsetClock(offset: TimeSpan.FromMinutes(minutes: 10)), store: store);
        var (self, ticks) = Self();

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "live")));
        File.WriteAllText(path: store.PromptOf(id: "live", turn: 1), contents: "turn 1");
        Assert.True(condition: store.TryWriteProcess(id: "live", process: new AgentProcessRecord(Executable: "claude", ProcessId: self, StartTicks: ticks), turn: 1));
        Assert.Equal(expected: "running", actual: Field(status: await StatusAsync(runs: later, id: "live"), name: "state"));
        var (gone, goneTicks) = Exited();

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "gone")));
        File.WriteAllText(path: store.PromptOf(id: "gone", turn: 1), contents: "turn 1");
        Assert.True(condition: store.TryWriteProcess(id: "gone", process: new AgentProcessRecord(Executable: "claude", ProcessId: gone, StartTicks: goneTicks), turn: 1));
        var status = await StatusAsync(runs: later, id: "gone");

        Assert.Equal(expected: "lost", actual: Field(status: status, name: "state"));
        Assert.Contains(expectedSubstring: "supervisor is gone", actualString: Field(status: status, name: "error"), comparisonType: StringComparison.Ordinal);
    }
    // Stopping a turn still being launched records it stopped (there is no process yet to end) ...
    [Fact]
    public async Task Stopping_a_turn_being_launched_records_it_stopped() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        File.WriteAllText(path: store.PromptOf(id: "lane", turn: 1), contents: "turn 1");
        var answer = await new AgentRuns(clock: TimeProvider.System, store: store).StopAsync(id: "lane");

        Assert.Equal(expected: "stopped", actual: Field(status: answer.Status!, name: "state"));
        Assert.Equal(expected: "stopped", actual: store.End(id: "lane", turn: 1)?.Reason);
    }
    // ... and the supervisor that launch then starts does not start the agent. (No prompt is written, so were it to try,
    // it would fail on the prompt rather than start a CLI.)
    [Fact]
    public async Task A_supervisor_does_not_start_a_turn_already_stopped() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        End(detail: "stopped by puck agents stop", id: "lane", reason: "stopped", store: store, turn: 1);
        var exitCode = await AgentSupervisor.RunAsync(clock: TimeProvider.System, id: "lane", session: null, store: store, timeoutMinutes: null, turn: 1);

        Assert.NotEqual(expected: 0, actual: exitCode);
        Assert.Null(@object: store.Process(id: "lane", turn: 1));
        Assert.Equal(expected: "stopped", actual: store.End(id: "lane", turn: 1)?.Reason);
        Assert.Contains(expectedSubstring: "the turn ended (stopped) before its agent started; it is not started.", actualString: File.ReadAllText(path: store.SupervisorLogOf(id: "lane", turn: 1)), comparisonType: StringComparison.Ordinal);
    }
    // StartAsync refuses what it can judge before it records anything.
    [Theory]
    [InlineData("gemini", true, "Reply OK.", null, "names no CLI: gemini (one of agy, claude, codex).")]
    [InlineData("claude", false, "Reply OK.", null, "does not exist.")]
    [InlineData("claude", true, " \n ", null, "the prompt is empty.")]
    [InlineData("claude", true, "Reply OK.", "-lane", "-lane is no run name: letters, digits, '-', '_' and '.', starting with a letter or digit, at most 80 characters.")]
    public async Task Start_refuses_before_recording_anything(string cli, bool worktreeExists, string prompt, string? id, string why) {
        using var scratch = new ScratchStore();
        var worktree = (worktreeExists ? scratch.Worktree : Path.Combine(path1: scratch.Worktree, path2: "missing"));
        var answer = await new AgentRuns(clock: TimeProvider.System, store: scratch.Store).StartAsync(cancellationToken: Token, request: new AgentStartRequest(Cli: cli, Id: id, Prompt: prompt, Worktree: worktree));

        Assert.Null(@object: answer.Status);
        Assert.EndsWith(expectedEndString: why, actualString: answer.Refusal, comparisonType: StringComparison.Ordinal);
        Assert.Empty(collection: scratch.Store.Ids());
    }
    [Fact]
    public async Task Send_refuses_an_empty_prompt() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Launch(scratch: scratch, id: "lane", supervisor: Exited(), turn: 1);
        File.WriteAllText(path: store.EventsOf(id: "lane", turn: 1), contents: AgentStreams.Text(cli: "claude", name: "first"));
        End(exitCode: 0, id: "lane", reason: "exited", store: store, turn: 1);
        Assert.Equal(expected: "the prompt is empty.", actual: (await new AgentRuns(clock: TimeProvider.System, store: store).SendAsync(cancellationToken: Token, id: "lane", prompt: "  ")).Refusal);
        Assert.False(condition: File.Exists(path: store.PromptOf(id: "lane", turn: 2)));
    }
    // A list names every run, oldest first; a brief status of a running turn carries no message and no log paths.
    [Fact]
    public async Task List_names_every_run_and_a_brief_status_leaves_out_the_logs() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store);

        Launch(scratch: scratch, id: "ended", supervisor: Exited(), turn: 1);
        File.WriteAllText(path: store.EventsOf(id: "ended", turn: 1), contents: AgentStreams.Text(cli: "claude", name: "first"));
        End(exitCode: 0, id: "ended", reason: "exited", store: store, turn: 1);
        Thread.Sleep(millisecondsTimeout: 20);
        Launch(scratch: scratch, id: "running", supervisor: Self(), turn: 1);
        var listed = await runs.ListAsync(cancellationToken: Token, running: false);

        Assert.Equal(expected: ["ended", "running"], actual: listed.Select(selector: static status => Field(status: status, name: "id")));
        Assert.All(collection: listed, action: static status => Assert.Null(@object: status["files"]));
        Assert.Equal(expected: "06993b575423c543fb783d2128837acc2a73166c", actual: Field(status: listed[0], name: "message"));
        Assert.False(condition: listed[1].ContainsKey(propertyName: "message"));
        Assert.NotNull(@object: (await StatusAsync(runs: runs, id: "running"))["files"]);
    }
    // A wait with no bound returns once the turn ends, with its final state.
    [Fact]
    public async Task A_wait_returns_when_the_turn_ends() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Launch(scratch: scratch, id: "lane", supervisor: Self(), turn: 1);
        var clock = new VirtualClock(start: store.Turn(id: "lane", turn: 1)!.CreatedUtc);
        var runs = new AgentRuns(clock: clock, store: store);
        var waiting = runs.WaitAsync(cancellationToken: Token, id: "lane", timeout: null);

        Assert.False(condition: waiting.IsCompleted);
        File.WriteAllText(path: store.EventsOf(id: "lane", turn: 1), contents: AgentStreams.Text(cli: "claude", name: "first"));
        End(exitCode: 0, id: "lane", reason: "exited", store: store, turn: 1);
        clock.Advance(by: TimeSpan.FromSeconds(seconds: 30));
        var answer = await waiting.WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 30), cancellationToken: Token);

        Assert.Equal(expected: "succeeded", actual: Field(status: answer.Status!, name: "state"));
    }
    // A bounded wait on a running turn ends at its bound and reports the turn still running.
    [Fact]
    public async Task A_bounded_wait_on_a_running_turn_returns_it_running() {
        using var scratch = new ScratchStore();

        Launch(scratch: scratch, id: "lane", supervisor: Self(), turn: 1);
        var clock = new VirtualClock(start: scratch.Store.Turn(id: "lane", turn: 1)!.CreatedUtc);
        var runs = new AgentRuns(clock: clock, store: scratch.Store);
        var bound = TimeSpan.FromMilliseconds(milliseconds: 200);
        var waiting = runs.WaitAsync(cancellationToken: Token, id: "lane", timeout: bound);

        await clock.ExpireAsync(ct: Token, dueTime: bound, pending: waiting);
        var answer = await waiting.WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 30), cancellationToken: Token);

        Assert.Equal(expected: "running", actual: Field(status: answer.Status!, name: "state"));
    }
    // Stopping a run whose turn has ended changes nothing.
    [Fact]
    public async Task Stopping_an_ended_turn_leaves_it_as_it_ended() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store);

        Launch(scratch: scratch, id: "lane", supervisor: Exited(), turn: 1);
        File.WriteAllText(path: store.EventsOf(id: "lane", turn: 1), contents: AgentStreams.Text(cli: "claude", name: "first"));
        End(exitCode: 0, id: "lane", reason: "exited", store: store, turn: 1);
        var answer = await runs.StopAsync(id: "lane");

        Assert.Null(@object: answer.Refusal);
        Assert.Equal(expected: "succeeded", actual: Field(status: answer.Status!, name: "state"));
        Assert.Equal(expected: "exited", actual: store.End(id: "lane", turn: 1)?.Reason);
    }
}
