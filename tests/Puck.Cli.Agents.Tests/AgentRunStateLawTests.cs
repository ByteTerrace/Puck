using System.Diagnostics;

using Puck.Testing;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="AgentRuns"/> derives a run's state from its store and its processes alone, on
/// its one clock: running while its supervisor's beat is fresh, its supervisor lives (the very process its record names)
/// or its launch is under way, lost when it is gone with no end recorded, succeeded only when the CLI exited and its own
/// end-of-turn event reported success, failed otherwise (with the CLI's error, or its exit and standard-error tail, or why
/// its supervisor never started), and stopped or timed-out as recorded whatever the stream says. A turn is continued only
/// once it has ended and only in a session the CLI reported. These laws start no CLI and no supervisor, and never stop a
/// running turn: a running turn here is this test process.</summary>
public sealed class AgentRunStateLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_stop_record_alone_cannot_release_a_live_agents_worktree_or_logs() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        var (self, ticks) = Self();
        scratch.Claim(id: "lane", turn: 1);
        scratch.Events(cli: "claude", id: "lane", stream: "first", turn: 1);
        Assert.True(condition: store.TryWriteProcess(id: "lane", process: new AgentProcessRecord(Executable: "fixture", ProcessId: self, StartTicks: ticks), turn: 1));
        scratch.End(id: "lane", reason: AgentEndReason.Stopped, turn: 1);

        Assert.Equal(expected: AgentRunState.Stopped, actual: (await StatusAsync(id: "lane", runs: runs)).State);
        Assert.Contains(expectedSubstring: "stopping", actualString: (await runs.SendAsync(cancellationToken: Token, id: "lane", prompt: "Continue.")).Refusal);
        Assert.Contains(expectedSubstring: "stopping", actualString: (await runs.RelayAsync(cancellationToken: Token, id: "lane", request: new AgentRelayRequest(Cli: "codex"))).Refusal);
        Assert.Null(@object: store.Relay(id: "lane"));
        Assert.Equal(expected: ["lane"], actual: runs.Prune(age: TimeSpan.Zero, cancellationToken: Token, dryRun: false).Running);
        Assert.NotNull(@object: store.Process(id: "lane", turn: 1));
    }
    [Fact]
    public void A_live_agent_keeps_its_run_even_after_its_supervisor_is_gone() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        var (self, ticks) = Self();
        scratch.Claim(at: DateTimeOffset.UnixEpoch, id: "lane", supervisor: (int.MaxValue, 0), turn: 1);
        Assert.True(condition: scratch.Store.TryWriteProcess(id: "lane", process: new AgentProcessRecord(Executable: "claude", ProcessId: self, StartTicks: ticks), turn: 1));

        Assert.Equal(expected: ["lane"], actual: runs.Prune(age: TimeSpan.Zero, cancellationToken: Token, dryRun: false).Running);
        Assert.Equal(expected: "lane", actual: Assert.Single(collection: runs.List(cancellationToken: Token, running: true)).Id);
    }

    private static (int Id, long Ticks) Self() {
        using var self = Process.GetCurrentProcess();

        return (self.Id, Puck.Hosting.ProcessInspection.StartTicks(process: self));
    }
    // A process that has exited: its id and start time as its launcher recorded them.
    private static (int Id, long Ticks) Exited() {
        // The process waits on its input until the law has read its start, which cannot be read once it has exited.
        using var process = Process.Start(startInfo: new ProcessStartInfo(arguments: "hash-object --stdin", fileName: "git") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false })!;
        var recorded = (process.Id, Puck.Hosting.ProcessInspection.StartTicks(process: process));

        process.StandardInput.Close();
        _ = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return recorded;
    }
    private static async Task<AgentStatus> StatusAsync(AgentRuns runs, string id) => Assert.IsType<AgentStatus>(@object: await runs.StatusAsync(cancellationToken: Token, id: id));

    [Fact]
    public async Task A_turn_whose_supervisor_lives_is_running() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(id: "lane", supervisor: Self(), turn: 1);
        scratch.Events(id: "lane", lines: AgentStreams.Lines(cli: "claude", name: "first")[..5], turn: 1);
        var status = await StatusAsync(id: "lane", runs: runs);

        Assert.Equal(expected: AgentRunState.Running, actual: status.State);
        Assert.Equal(expected: AgentStreams.ClaudeSession, actual: status.Session);
        Assert.Null(@object: status.Error);
        Assert.Single(collection: runs.List(cancellationToken: Token, running: true));
    }
    [Fact]
    public async Task Only_a_fresh_beat_keeps_a_turn_running_without_a_visible_supervisor() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock(start: DateTimeOffset.UtcNow);
        var runs = new AgentRuns(clock: clock, store: scratch.Store);

        scratch.Claim(at: clock.GetUtcNow(), id: "lane", supervisor: Exited(), turn: 1);
        scratch.Beat(at: clock.GetUtcNow(), id: "lane", turn: 1);
        Assert.Equal(expected: AgentRunState.Running, actual: (await StatusAsync(id: "lane", runs: runs)).State);
        Assert.Single(collection: runs.List(cancellationToken: Token, running: true));
        clock.Advance(by: AgentRuns.HeartbeatFresh);
        Assert.Equal(expected: AgentRunState.Lost, actual: (await StatusAsync(id: "lane", runs: runs)).State);
        Assert.Empty(collection: runs.List(cancellationToken: Token, running: true));
    }
    // Quiet time is the supervisor's own account of when the stream's latest line arrived, measured on the runs' clock: no
    // file time enters it, and it never ends a turn.
    [Fact]
    public async Task Quiet_time_tracks_the_latest_event_independently_of_the_beat_and_never_ends_a_turn() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock(start: DateTimeOffset.UtcNow);
        var runs = new AgentRuns(clock: clock, store: scratch.Store);

        scratch.Claim(at: clock.GetUtcNow(), id: "lane", supervisor: (int.MaxValue, 0), turn: 1);
        Assert.Null(value: scratch.Store.Turn(id: "lane", turn: 1)!.TimeoutMinutes);
        clock.Advance(by: TimeSpan.FromHours(hours: 24));
        scratch.Beat(at: clock.GetUtcNow(), id: "lane", turn: 1);
        var quiet = Assert.Single(collection: runs.List(cancellationToken: Token, running: true));

        Assert.Equal(expected: 1440, actual: quiet.QuietMinutes);
        Assert.Contains(expectedSubstring: "quiet 1440 min", actualString: AgentText.Describe(status: quiet));
        scratch.Events(cli: "claude", id: "lane", stream: "first", turn: 1);
        scratch.Beat(at: clock.GetUtcNow(), id: "lane", lastEvent: clock.GetUtcNow().AddSeconds(seconds: -19), turn: 1);
        var recent = await StatusAsync(id: "lane", runs: runs);

        Assert.Equal(expected: 0.3, actual: recent.QuietMinutes);
        Assert.DoesNotContain(expectedSubstring: "quiet ", actualString: AgentText.Describe(status: recent));
        scratch.End(exitCode: 0, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        Assert.Null(value: (await StatusAsync(id: "lane", runs: runs)).QuietMinutes);
    }
    [Fact]
    public async Task A_turn_whose_supervisor_is_gone_with_no_end_is_lost() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(id: "lane", supervisor: Exited(), turn: 1);
        var status = await StatusAsync(id: "lane", runs: runs);

        Assert.Equal(expected: AgentRunState.Lost, actual: status.State);
        Assert.Contains(expectedSubstring: "supervisor is gone", actualString: status.Error, comparisonType: StringComparison.Ordinal);
        Assert.Empty(collection: runs.List(cancellationToken: Token, running: true));
    }
    // A later process that reuses the supervisor's id is not the supervisor: its start time tells them apart.
    [Fact]
    public async Task A_process_reusing_the_supervisors_id_does_not_keep_the_turn_running() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock(start: DateTimeOffset.UtcNow);

        var (self, ticks) = Self();

        scratch.Claim(at: clock.GetUtcNow(), id: "lane", supervisor: (self, (ticks - TimeSpan.TicksPerSecond)), turn: 1);
        Assert.Equal(expected: AgentRunState.Lost, actual: (await StatusAsync(runs: new AgentRuns(clock: clock, store: scratch.Store), id: "lane")).State);
    }
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("agy")]
    [Theory]
    public async Task A_turn_that_exited_after_its_CLI_reported_success_succeeded(string cli) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);
        var reading = AgentStreams.Cli(cli: cli).Read(lines: AgentStreams.Lines(cli: cli, name: "first"));

        scratch.Claim(cli: cli, id: "lane", supervisor: Exited(), turn: 1);
        scratch.Events(cli: cli, id: "lane", stream: "first", turn: 1);
        scratch.End(exitCode: 0, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        var status = await StatusAsync(id: "lane", runs: runs);

        Assert.Equal(expected: AgentRunState.Succeeded, actual: status.State);
        Assert.Equal(expected: reading.Session, actual: status.Session);
        Assert.Equal(expected: reading.Message, actual: status.Message);
        Assert.Null(@object: status.Error);
        Assert.Equal(expected: 0, actual: status.ExitCode);
        // A run that is no leg of a relay answers without one.
        Assert.Null(@object: status.Relay);
    }
    // Exiting 0 is not success: a CLI that ends without its end-of-turn event failed, and its standard error's tail says
    // what it last complained of.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_turn_that_exited_without_its_end_of_turn_event_failed_with_its_stderr_tail(int exitCode) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(id: "lane", supervisor: Exited(), turn: 1);
        scratch.Events(id: "lane", lines: AgentStreams.Lines(cli: "claude", name: "first")[..^1], turn: 1);
        File.WriteAllText(path: scratch.Store.ErrorsOf(id: "lane", turn: 1), contents: "starting\nfirst complaint\r\n\nsecond complaint\nthird complaint\n");
        scratch.End(exitCode: exitCode, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        var status = await StatusAsync(id: "lane", runs: runs);

        Assert.Equal(expected: AgentRunState.Failed, actual: status.State);
        Assert.Equal(expected: $"claude exited {exitCode} without ending its turn: first complaint | second complaint | third complaint", actual: status.Error);
    }
    [Fact]
    public async Task A_turn_that_exited_with_no_stderr_failed_and_says_so_plainly() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(id: "lane", supervisor: Exited(), turn: 1);
        scratch.End(exitCode: 3, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        Assert.Equal(expected: "claude exited 3 without ending its turn.", actual: (await StatusAsync(id: "lane", runs: runs)).Error);
    }
    // A long standard error costs no more than a short one: only its end is read.
    [Fact]
    public async Task The_stderr_tail_is_the_end_of_a_long_log() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(id: "lane", supervisor: Exited(), turn: 1);
        File.WriteAllText(path: scratch.Store.ErrorsOf(id: "lane", turn: 1), contents: (string.Concat(values: Enumerable.Repeat(count: 200_000, element: "noise noise noise\n")) + "the last complaint\n"));
        scratch.End(exitCode: 1, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        Assert.EndsWith(expectedEndString: "noise noise noise | noise noise noise | the last complaint", actualString: (await StatusAsync(id: "lane", runs: runs)).Error, comparisonType: StringComparison.Ordinal);
    }
    [InlineData("claude", "api_error: ")]
    [InlineData("codex", "The 'no-such-model-puck' model")]
    [InlineData("agy", "ERROR: ")]
    [Theory]
    public async Task A_turn_whose_CLI_reported_failure_failed_with_the_CLIs_error(string cli, string error) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(cli: cli, id: "lane", supervisor: Exited(), turn: 1);
        scratch.Events(cli: cli, id: "lane", stream: "failed", turn: 1);
        File.WriteAllText(path: scratch.Store.ErrorsOf(id: "lane", turn: 1), contents: "the stderr is not the error when the stream has one\n");
        scratch.End(exitCode: 1, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        var status = await StatusAsync(id: "lane", runs: runs);

        Assert.Equal(expected: AgentRunState.Failed, actual: status.State);
        Assert.StartsWith(expectedStartString: error, actualString: status.Error, comparisonType: StringComparison.Ordinal);
    }
    // Claude Code's stopped smoke turn had already reported success when `stop` ended it (it was holding a background
    // task open): the recorded stop outranks the stream.
    [Fact]
    public async Task A_stopped_turn_is_stopped_whatever_its_stream_reported() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Assert.True(condition: AgentCli.Claude.Read(lines: AgentStreams.Lines(cli: "claude", name: "stopped")).Succeeded);
        scratch.Claim(id: "lane", supervisor: Exited(), turn: 1);
        scratch.Events(cli: "claude", id: "lane", stream: "stopped", turn: 1);
        scratch.End(detail: "stopped by puck agents stop", id: "lane", reason: AgentEndReason.Stopped, turn: 1);
        Assert.Equal(expected: AgentRunState.Stopped, actual: (await StatusAsync(id: "lane", runs: runs)).State);
    }
    [Fact]
    public async Task A_timed_out_turn_is_timed_out() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(id: "lane", supervisor: Exited(), turn: 1);
        scratch.Events(cli: "claude", id: "lane", stream: "stopped", turn: 1);
        scratch.End(detail: "stopped after 1 minutes", exitCode: -1, id: "lane", reason: AgentEndReason.TimedOut, turn: 1);
        Assert.Equal(expected: AgentRunState.TimedOut, actual: (await StatusAsync(id: "lane", runs: runs)).State);
    }
    // A supervisor that never started leaves the turn's claim, its prompt and an end record but no supervisor record: the
    // turn is the run's latest, failed, and says why.
    [Fact]
    public async Task A_turn_whose_supervisor_never_started_failed_and_says_why() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(id: "lane", turn: 1);
        scratch.End(detail: "the supervisor did not start: access is denied", id: "lane", reason: AgentEndReason.NotStarted, turn: 1);
        var status = await StatusAsync(id: "lane", runs: runs);

        Assert.Equal(expected: 1, actual: status.Turn);
        Assert.Equal(expected: AgentRunState.Failed, actual: status.State);
        Assert.Equal(expected: "the supervisor did not start: access is denied", actual: status.Error);
        var brief = Assert.Single(collection: runs.List(cancellationToken: Token, running: false));

        Assert.Equal(expected: AgentRunState.Failed, actual: brief.State);
        Assert.Equal(expected: status.Error, actual: brief.Error);
        Assert.Equal(expected: 1, actual: brief.Turn);
        Assert.Null(@object: brief.Files);
    }
    // Between the claim and the supervisor record a turn is being launched: running, so no second launcher takes the turn
    // and no waiter gives up on it; a launcher that never finished leaves it lost once no launch could still be going,
    // judged from the claim's time on the runs' clock.
    [Fact]
    public async Task A_turn_being_launched_is_running_until_no_launch_could_still_be_going() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock(start: DateTimeOffset.UtcNow);
        var runs = new AgentRuns(clock: clock, store: scratch.Store);

        scratch.Claim(at: clock.GetUtcNow(), id: "lane", turn: 1);
        Assert.Equal(expected: AgentRunState.Running, actual: (await StatusAsync(id: "lane", runs: runs)).State);
        clock.Advance(by: AgentRuns.LaunchGrace);
        var later = await StatusAsync(id: "lane", runs: runs);

        Assert.Equal(expected: AgentRunState.Lost, actual: later.State);
        Assert.Contains(expectedSubstring: "never recorded a supervisor", actualString: later.Error, comparisonType: StringComparison.Ordinal);
    }
    [Fact]
    public async Task Send_queues_without_claiming_another_running_turn() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(id: "lane", supervisor: Exited(), turn: 1);
        scratch.Events(cli: "claude", id: "lane", stream: "first", turn: 1);
        scratch.End(exitCode: 0, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        scratch.Claim(id: "lane", session: AgentStreams.ClaudeSession, supervisor: Self(), turn: 2);
        var answer = await runs.SendAsync(cancellationToken: Token, id: "lane", prompt: "a third turn");

        Assert.Contains(expectedSubstring: "queued", actualString: StandInLauncher.Status(answer: answer).Activity);
        Assert.Null(@object: scratch.Store.Turn(id: "lane", turn: 3));
    }
    // Antigravity's failed turn named the conversation "": there is no session to continue, so send refuses rather than
    // continue `--conversation ""`.
    [Theory]
    [InlineData("agy", "failed")]
    [InlineData("claude", null)]
    public async Task Send_is_refused_when_no_turn_reported_a_session(string cli, string? stream) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(cli: cli, id: "lane", supervisor: Exited(), turn: 1);
        if (stream is not null) { scratch.Events(cli: cli, id: "lane", stream: stream, turn: 1); }
        scratch.End(exitCode: 1, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        var answer = await runs.SendAsync(cancellationToken: Token, id: "lane", prompt: "try again");

        Assert.Null(@object: answer.Status);
        Assert.Equal(expected: "lane never reported a session to continue; start a new run instead.", actual: answer.Refusal);
        Assert.Null(@object: scratch.Store.Turn(id: "lane", turn: 2));
    }
    [Fact]
    public async Task Every_operation_refuses_a_run_that_does_not_exist() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Assert.Null(@object: await runs.StatusAsync(cancellationToken: Token, id: "nobody"));
        Assert.Equal(expected: "no run is named nobody.", actual: (await runs.SendAsync(cancellationToken: Token, id: "nobody", prompt: "hello")).Refusal);
        Assert.Equal(expected: "no run is named nobody.", actual: (await runs.WaitAsync(cancellationToken: Token, id: "nobody", timeout: TimeSpan.Zero)).Refusal);
        Assert.Equal(expected: "no run is named nobody.", actual: (await runs.StopAsync(cancellationToken: Token, id: "nobody")).Refusal);
        Assert.Equal(expected: "no run is named nobody.", actual: (await runs.RelayAsync(id: "nobody", request: new AgentRelayRequest(Cli: "codex"), cancellationToken: Token)).Refusal);
    }
    // A run record that names no CLI is no run: it is left out of the list, and no operation reaches it.
    [Fact]
    public async Task A_run_naming_an_unknown_CLI_is_no_run() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(id: "other", supervisor: Exited(), turn: 1);
        File.WriteAllText(path: scratch.Store.FileOf(id: "other", name: "run.json"), contents: File.ReadAllText(path: scratch.Store.FileOf(id: "other", name: "run.json")).Replace(comparisonType: StringComparison.Ordinal, newValue: "\"unknown\"", oldValue: "\"claude\""));
        Assert.Empty(collection: runs.List(cancellationToken: Token, running: false));
        Assert.NotNull(@object: (await runs.WaitAsync(id: "other", timeout: TimeSpan.Zero, cancellationToken: Token)).Refusal);
        Assert.NotNull(@object: (await runs.StopAsync(cancellationToken: Token, id: "other")).Refusal);
    }
    // A run record with no turn is a first launch writing its claim, or one that never did.
    [Fact]
    public async Task A_run_with_no_turn_is_running_while_its_launch_could_be_under_way_then_lost() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock(start: DateTimeOffset.UtcNow);
        var runs = new AgentRuns(clock: clock, store: scratch.Store);

        Assert.True(condition: scratch.Store.TryCreate(run: scratch.Run(created: clock.GetUtcNow(), id: "lane")));
        var status = Assert.Single(collection: runs.List(cancellationToken: Token, running: true));

        Assert.Equal(expected: 0, actual: status.Turn);
        Assert.Equal(expected: AgentRunState.Running, actual: status.State);
        Assert.NotNull(@object: (await runs.WaitAsync(id: "lane", timeout: TimeSpan.Zero, cancellationToken: Token)).Refusal);
        Assert.NotNull(@object: (await runs.StopAsync(cancellationToken: Token, id: "lane")).Refusal);
        clock.Advance(by: AgentRuns.LaunchGrace);
        Assert.Equal(expected: AgentRunState.Lost, actual: (await StatusAsync(id: "lane", runs: runs)).State);
    }
    // A launcher ended after starting the supervisor records no supervisor, but the supervisor recorded the agent it
    // started: the turn runs while that agent lives, however long after the claim.
    [Fact]
    public async Task A_turn_whose_launcher_ended_after_starting_it_runs_while_its_agent_lives() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock(start: DateTimeOffset.UtcNow);
        var runs = new AgentRuns(clock: clock, store: scratch.Store);

        var (self, ticks) = Self();
        var (gone, goneTicks) = Exited();

        scratch.Claim(at: clock.GetUtcNow(), id: "live", turn: 1);
        Assert.True(condition: scratch.Store.TryWriteProcess(id: "live", process: new AgentProcessRecord(Executable: "claude", ProcessId: self, StartTicks: ticks), turn: 1));
        scratch.Claim(at: clock.GetUtcNow(), id: "gone", turn: 1);
        Assert.True(condition: scratch.Store.TryWriteProcess(id: "gone", process: new AgentProcessRecord(Executable: "claude", ProcessId: gone, StartTicks: goneTicks), turn: 1));
        clock.Advance(by: TimeSpan.FromMinutes(minutes: 10));
        Assert.Equal(expected: AgentRunState.Running, actual: (await StatusAsync(id: "live", runs: runs)).State);
        var status = await StatusAsync(id: "gone", runs: runs);

        Assert.Equal(expected: AgentRunState.Lost, actual: status.State);
        Assert.Contains(expectedSubstring: "supervisor is gone", actualString: status.Error, comparisonType: StringComparison.Ordinal);
    }
    // Stopping a turn still being launched records it stopped (there is no process yet to end) ...
    [Fact]
    public async Task Stopping_a_turn_being_launched_records_it_stopped() {
        using var scratch = new ScratchStore();

        scratch.Claim(id: "lane", turn: 1);
        var answer = await new AgentRuns(clock: TimeProvider.System, store: scratch.Store).StopAsync(cancellationToken: Token, id: "lane");

        Assert.Equal(expected: AgentRunState.Stopped, actual: StandInLauncher.Status(answer: answer).State);
        Assert.Equal(expected: AgentEndReason.Stopped, actual: scratch.Store.End(id: "lane", turn: 1)?.Reason);
    }
    // ... and the supervisor that launch then starts does not start the agent. (No prompt is written, so were it to try,
    // it would fail on the prompt rather than start a CLI.)
    [Fact]
    public async Task A_supervisor_does_not_start_a_turn_already_stopped() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        scratch.End(detail: "stopped by puck agents stop", id: "lane", reason: AgentEndReason.Stopped, turn: 1);
        var exitCode = await AgentSupervisor.RunAsync(clock: TimeProvider.System, id: "lane", store: store, turn: 1);

        Assert.NotEqual(actual: exitCode, expected: 0);
        Assert.Null(@object: store.Process(id: "lane", turn: 1));
        Assert.Null(@object: store.Summary(id: "lane", turn: 1));
        Assert.Equal(expected: AgentEndReason.Stopped, actual: store.End(id: "lane", turn: 1)?.Reason);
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
        Assert.Empty(collection: scratch.Store.Runs());
    }
    [Fact]
    public void ValidateStart_checks_CLI_installation_prompt_and_run_name() {
        using var scratch = new ScratchStore();

        scratch.Claim(id: "taken", turn: 1);
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: scratch.Store), store: scratch.Store);

        Assert.Null(@object: runs.ValidateStart(cli: "codex", id: "fresh", prompt: "Work."));
        Assert.Contains(expectedSubstring: "names no CLI", actualString: runs.ValidateStart(cli: "gemini", prompt: "Work."));
        Assert.Equal(expected: AgentRefusals.EmptyPrompt, actual: runs.ValidateStart(cli: "codex", prompt: "  "));
        Assert.Equal(expected: AgentRefusals.InvalidId(id: "-bad"), actual: runs.ValidateStart(cli: "codex", id: "-bad", prompt: "Work."));
        Assert.Contains(expectedSubstring: "already exists", actualString: runs.ValidateStart(cli: "codex", id: "taken", prompt: "Work."));

        var uninstalled = new AgentRuns(clock: TimeProvider.System, launcher: new UninstalledLauncher(), store: scratch.Store);

        Assert.Equal(expected: AgentRefusals.NotInstalled(cli: AgentCli.Codex), actual: uninstalled.ValidateStart(cli: "codex", prompt: "Work."));
    }

    private sealed class UninstalledLauncher : IAgentLauncher {
        public bool Installed(AgentCli cli) => false;
        public Task LaunchAsync(AgentRunRecord run, int turn) => Task.CompletedTask;
    }

    [Fact]
    public async Task Send_refuses_an_empty_prompt() {
        using var scratch = new ScratchStore();

        scratch.Claim(id: "lane", supervisor: Exited(), turn: 1);
        scratch.Events(cli: "claude", id: "lane", stream: "first", turn: 1);
        scratch.End(exitCode: 0, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        Assert.Equal(expected: "the prompt is empty.", actual: (await new AgentRuns(clock: TimeProvider.System, store: scratch.Store).SendAsync(cancellationToken: Token, id: "lane", prompt: "  ")).Refusal);
        Assert.Null(@object: scratch.Store.Turn(id: "lane", turn: 2));
    }
    // A list names every run, oldest first, by its brief status: no log paths and no Git, its message clipped.
    [Fact]
    public async Task List_names_every_run_and_a_brief_status_leaves_out_the_logs() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);
        var said = new string(c: 'x', count: 1000);

        scratch.Claim(id: "ended", supervisor: Exited(), turn: 1);
        scratch.Events(cli: "claude", id: "ended", stream: "first", turn: 1);
        scratch.End(exitCode: 0, id: "ended", reason: AgentEndReason.Exited, turn: 1);
        Thread.Sleep(millisecondsTimeout: 20);
        scratch.Claim(id: "running", supervisor: Self(), turn: 1);
        scratch.Events(id: "running", lines: [$$$"""{"type":"assistant","message":{"content":[{"type":"text","text":"{{{said}}}"}]}}"""], turn: 1);
        var listed = runs.List(cancellationToken: Token, running: false);

        Assert.Equal(expected: ["ended", "running"], actual: listed.Select(selector: static status => status.Id));
        Assert.All(collection: listed, action: static status => Assert.Null(@object: status.Files));
        Assert.Equal(expected: "06993b575423c543fb783d2128837acc2a73166c", actual: listed[0].Message);
        Assert.Equal(expected: 400, actual: listed[1].Message?.Length);
        Assert.Equal(expected: said, actual: (await StatusAsync(id: "running", runs: runs)).Message);
        Assert.NotNull(@object: (await StatusAsync(id: "running", runs: runs)).Files);
    }
    // A wait with no bound returns once the turn ends, with its final state.
    [Fact]
    public async Task A_wait_returns_when_the_turn_ends() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock(start: DateTimeOffset.UtcNow);
        var runs = new AgentRuns(clock: clock, store: scratch.Store);

        scratch.Claim(at: clock.GetUtcNow(), id: "lane", supervisor: Self(), turn: 1);
        var waiting = runs.WaitAsync(cancellationToken: Token, id: "lane", timeout: null);

        Assert.False(condition: waiting.IsCompleted);
        scratch.Events(cli: "claude", id: "lane", stream: "first", turn: 1);
        scratch.End(exitCode: 0, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        clock.Advance(by: TimeSpan.FromSeconds(seconds: 30));
        var answer = await waiting.WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 30), cancellationToken: Token);

        Assert.Equal(expected: AgentRunState.Succeeded, actual: StandInLauncher.Status(answer: answer).State);
    }
    // A bounded wait on a running turn ends at its bound, on the runs' clock, and reports the turn still running; while it
    // waits it tells its progress at the interval asked for.
    [Fact]
    public async Task A_bounded_wait_ends_at_its_bound_on_the_runs_clock_and_tells_its_progress() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock(start: DateTimeOffset.UtcNow);
        var runs = new AgentRuns(clock: clock, store: scratch.Store);
        var bound = TimeSpan.FromSeconds(seconds: 20);
        var interval = TimeSpan.FromSeconds(seconds: 7);
        List<(TimeSpan At, string Text)> told = [];

        scratch.Claim(at: clock.GetUtcNow(), id: "lane", supervisor: Self(), turn: 1);
        scratch.Events(id: "lane", lines: AgentStreams.Lines(cli: "claude", name: "first")[..5], turn: 1);
        var waiting = runs.WaitAsync(cancellationToken: Token, every: interval, id: "lane", progress: line => told.Add(item: (clock.Elapsed, line)), timeout: bound);

        // The deadline belongs to the caller. A change to the internal polling cadence need not change this law.
        await clock.ExpireAsync(ct: Token, dueTime: bound, pending: waiting).WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 30), cancellationToken: Token);
        var answer = await waiting.WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 30), cancellationToken: Token);

        Assert.Equal(expected: AgentRunState.Running, actual: StandInLauncher.Status(answer: answer).State);
        Assert.NotEmpty(collection: told);
        var previous = TimeSpan.Zero;

        foreach (var (at, text) in told) {
            Assert.True(condition: ((at - previous) >= interval));
            Assert.Contains(actualString: text, expectedSubstring: "lane");
            Assert.Contains(actualString: text, expectedSubstring: "turn 1");
            Assert.Contains(actualString: text, expectedSubstring: "5 events");
            previous = at;
        }
    }
    // Stopping a run whose turn has ended changes nothing.
    [Fact]
    public async Task Stopping_an_ended_turn_leaves_it_as_it_ended() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(id: "lane", supervisor: Exited(), turn: 1);
        scratch.Events(cli: "claude", id: "lane", stream: "first", turn: 1);
        scratch.End(exitCode: 0, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        var answer = await runs.StopAsync(cancellationToken: Token, id: "lane");

        Assert.Equal(expected: AgentRunState.Succeeded, actual: StandInLauncher.Status(answer: answer).State);
        Assert.Equal(expected: AgentEndReason.Exited, actual: scratch.Store.End(id: "lane", turn: 1)?.Reason);
    }
}
