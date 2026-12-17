using System.Diagnostics;
using System.Text.Json;

using Puck.Testing;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="AgentRunStore"/> stamps the format version and writer it writes in
/// <c>run.json</c>, <c>turn-&lt;n&gt;.json</c> and the store root's <c>format</c> file, reads legacy format-1 turns
/// (inline supervisor in <c>turn-&lt;n&gt;.json</c>, <c>turn-&lt;n&gt;.heartbeat</c> and <c>events.jsonl</c> write time)
/// without misreading quiet time or liveness, keeps format-2 quiet time free of file timestamps, and refuses to judge or
/// act on any run or store carrying a newer or unrecognized format—naming the writer that can read it instead.</summary>
public sealed class AgentStoreFormatLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static (int Id, long Ticks) Exited() {
        // The process waits on its input until the law has read its start, which cannot be read once it has exited.
        using var process = Process.Start(startInfo: new ProcessStartInfo(arguments: "hash-object --stdin", fileName: "git") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false })!;
        var recorded = (process.Id, Puck.Hosting.ProcessInspection.StartTicks(process: process));

        process.StandardInput.Close();
        _ = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return recorded;
    }
    private static async Task<AgentStatus> StatusAsync(AgentRuns runs, string id) =>
        Assert.IsType<AgentStatus>(@object: await runs.StatusAsync(cancellationToken: Token, id: id));

    [Fact]
    public void New_runs_and_turns_stamp_format_2_and_never_downgrade_a_newer_store_format() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "first")));
        Assert.True(condition: store.TryClaimTurn(id: "first", turn: new AgentTurnRecord(CreatedUtc: DateTimeOffset.UtcNow, Turn: 1)));

        var run = store.Run(id: "first");
        var turn = store.Turn(id: "first", turn: 1);
        var rootFormat = store.StoreFormat();

        Assert.NotNull(@object: run);
        Assert.NotNull(@object: turn);
        Assert.NotNull(@object: rootFormat);
        Assert.Equal(AgentRunStore.Format, run.Format);
        Assert.Equal(AgentRunStore.Format, turn.Format);
        Assert.Equal(AgentRunStore.Format, rootFormat.Format);

        var runJson = JsonDocument.Parse(File.ReadAllText(path: store.FileOf(id: "first", name: "run.json"))).RootElement;

        Assert.Equal(AgentRunStore.Format, runJson.GetProperty(propertyName: "format").GetInt32());
        Assert.True(condition: runJson.TryGetProperty(propertyName: "writer", value: out _));

        // A format-2 writer never overwrites a newer store format stamp with its own older version.
        File.WriteAllText(
            path: Path.Combine(path1: store.Root, path2: "format"),
            contents: """{"format":3,"revision":"future-rev","checkout":"D:/worktrees/future","build":"D:/builds/future"}"""
        );
        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "second")));
        Assert.True(condition: store.TryClaimTurn(id: "second", turn: new AgentTurnRecord(CreatedUtc: DateTimeOffset.UtcNow, Turn: 1)));
        var preserved = store.StoreFormat();

        Assert.NotNull(@object: preserved);
        Assert.Equal(3, preserved.Format);
        Assert.Equal("future-rev", preserved.Revision);
        Assert.Equal("D:/worktrees/future", preserved.Checkout);
    }
    [Fact]
    public async Task Legacy_format_1_runs_read_inline_supervisor_heartbeat_and_stream_activity_accurately() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var now = DateTimeOffset.UtcNow;
        var created = now.AddMinutes(minutes: -80);

        var (deadPid, deadTicks) = Exited();
        var clock = new VirtualClock(start: now);
        var runs = new AgentRuns(clock: clock, store: store);

        Directory.CreateDirectory(path: store.RunDirectory(id: "legacy"));
        File.WriteAllText(
            path: store.FileOf(id: "legacy", name: "run.json"),
            contents: $$"""{"id":"legacy","cli":"claude","worktree":{{JsonSerializer.Serialize(scratch.Worktree)}},"extra":[],"createdUtc":"{{created:O}}","machine":"m"}"""
        );
        File.WriteAllText(
            path: store.FileOf(id: "legacy", name: "turn-1.json"),
            contents: $$"""{"turn":1,"createdUtc":"{{created:O}}","supervisorId":{{deadPid}},"supervisorStartTicks":{{deadTicks}},"detached":true}"""
        );
        File.WriteAllText(path: store.PromptOf(id: "legacy", turn: 1), contents: "work");
        File.WriteAllText(path: store.HeartbeatOf(id: "legacy", turn: 1), contents: now.ToString(format: "O"));
        scratch.Events(id: "legacy", turn: 1, lines: AgentStreams.Lines(cli: "claude", name: "first")[..5]);
        File.SetLastWriteTimeUtc(path: store.EventsOf(id: "legacy", turn: 1), lastWriteTimeUtc: now.UtcDateTime.AddSeconds(value: -18));

        var live = await StatusAsync(id: "legacy", runs: runs);

        Assert.Equal(AgentRunState.Running, live.State);
        Assert.True(condition: live.Detached);
        Assert.NotNull(value: live.QuietMinutes);
        Assert.True(condition: (live.QuietMinutes < 1.0), userMessage: $"Expected format-1 quietMinutes < 1 from recent events.jsonl, got {live.QuietMinutes}.");

        // Once the format-1 heartbeat goes stale with no visible process, the turn reads lost and stats/prune age it from the beat.
        clock.Advance(by: AgentRuns.HeartbeatFresh);
        var lost = await StatusAsync(id: "legacy", runs: runs);

        Assert.Equal(AgentRunState.Lost, lost.State);
        Assert.Null(value: lost.QuietMinutes);

        var stats = await runs.StatsAsync(cancellationToken: Token);
        var row = Assert.Single(collection: stats.Runs);

        Assert.InRange(row.Minutes, 79.9, 80.1);

        Assert.Empty(collection: runs.Prune(age: TimeSpan.FromMinutes(minutes: 10), dryRun: true, cancellationToken: Token).Removed);
        clock.Advance(by: TimeSpan.FromMinutes(minutes: 10));
        Assert.Equal(["legacy"], runs.Prune(age: TimeSpan.FromMinutes(minutes: 10), dryRun: true, cancellationToken: Token).Removed);
    }
    [Fact]
    public async Task Unversioned_format_2_runs_keep_reading_and_never_use_file_timestamps_for_quiet_time() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var now = DateTimeOffset.UtcNow;
        var created = now.AddMinutes(minutes: -80);
        var clock = new VirtualClock(start: now);
        var runs = new AgentRuns(clock: clock, store: store);

        var (deadPid, deadTicks) = Exited();

        Directory.CreateDirectory(path: store.RunDirectory(id: "unversioned-v2"));
        File.WriteAllText(
            path: store.FileOf(id: "unversioned-v2", name: "run.json"),
            contents: $$"""{"id":"unversioned-v2","cli":"claude","worktree":{{JsonSerializer.Serialize(scratch.Worktree)}},"extra":[],"createdUtc":"{{created:O}}","machine":"m"}"""
        );
        File.WriteAllText(
            path: store.FileOf(id: "unversioned-v2", name: "turn-1.json"),
            contents: $$"""{"turn":1,"createdUtc":"{{created:O}}"}"""
        );
        Assert.True(condition: store.TryWriteSupervisor(id: "unversioned-v2", turn: 1, supervisor: new AgentSupervisorRecord(Build: "b", Detached: true, ProcessId: deadPid, StartTicks: deadTicks)));
        scratch.Beat(id: "unversioned-v2", turn: 1, at: now, lastEvent: null);
        scratch.Events(id: "unversioned-v2", turn: 1, lines: AgentStreams.Lines(cli: "claude", name: "first")[..5]);
        File.SetLastWriteTimeUtc(path: store.EventsOf(id: "unversioned-v2", turn: 1), lastWriteTimeUtc: now.UtcDateTime);

        var status = await StatusAsync(id: "unversioned-v2", runs: runs);

        Assert.Equal(AgentRunState.Running, status.State);
        Assert.Equal(80.0, status.QuietMinutes);
    }
    [Fact]
    public async Task Newer_run_format_refuses_reads_mutations_and_pruning_and_names_the_writer() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        // An old ended format-2 run in the same store must not be deleted when prune refuses on a format-3 run.
        scratch.Claim(id: "old-v2", turn: 1, at: DateTimeOffset.UtcNow.AddDays(days: -5));
        scratch.Events(cli: "claude", id: "old-v2", stream: "first", turn: 1);
        scratch.End(id: "old-v2", turn: 1, reason: AgentEndReason.Exited, exitCode: 0, at: DateTimeOffset.UtcNow.AddDays(days: -5));

        Directory.CreateDirectory(path: store.RunDirectory(id: "future-run"));
        File.WriteAllText(
            path: store.FileOf(id: "future-run", name: "run.json"),
            contents: """{"id":"future-run","format":3,"writer":{"revision":"9999aaaa","checkout":"D:/worktrees/future","build":"D:/builds/future"},"shape":"unknown"}"""
        );

        var statusError = await Assert.ThrowsAsync<AgentStoreFormatException>(testCode: () => runs.StatusAsync(cancellationToken: Token, id: "future-run"));

        Assert.Equal(3, statusError.Recorded);
        Assert.Equal(AgentRunStore.Format, statusError.Spoken);
        Assert.Equal("future-run", statusError.RunId);
        Assert.Contains("format 3", statusError.Message, StringComparison.Ordinal);
        Assert.Contains($"format {AgentRunStore.Format}", statusError.Message, StringComparison.Ordinal);
        Assert.Contains("9999aaaa", statusError.Message, StringComparison.Ordinal);
        Assert.Contains("D:/worktrees/future", statusError.Message, StringComparison.Ordinal);

        Assert.Throws<AgentStoreFormatException>(testCode: () => runs.List(running: true, cancellationToken: Token));
        Assert.Throws<AgentStoreFormatException>(testCode: () => runs.List(running: false, cancellationToken: Token));
        await Assert.ThrowsAsync<AgentStoreFormatException>(testCode: () => runs.StatsAsync(cancellationToken: Token));
        Assert.Throws<AgentStoreFormatException>(testCode: () => runs.Prune(age: TimeSpan.Zero, dryRun: false, cancellationToken: Token));
        Assert.True(condition: Directory.Exists(path: store.RunDirectory(id: "old-v2")));

        var relayAnswer = await runs.RelayAsync(cancellationToken: Token, id: "future-run", request: new AgentRelayRequest(Cli: "codex"));
        var sendAnswer = await runs.SendAsync(cancellationToken: Token, id: "future-run", prompt: "Continue.");
        var stopAnswer = await runs.StopAsync(cancellationToken: Token, id: "future-run");
        var waitAnswer = await runs.WaitAsync(cancellationToken: Token, id: "future-run", timeout: TimeSpan.FromSeconds(seconds: 1));

        foreach (var answer in new[] { relayAnswer, sendAnswer, stopAnswer, waitAnswer }) {
            Assert.True(condition: answer.Refused);
            Assert.Contains("format 3", answer.Refusal, StringComparison.Ordinal);
            Assert.Contains("D:/worktrees/future", answer.Refusal, StringComparison.Ordinal);
        }
        Assert.False(condition: File.Exists(path: store.FileOf(id: "future-run", name: "relay.json")));
        Assert.False(condition: File.Exists(path: store.FileOf(id: "future-run", name: "turn-1.end.json")));
        Assert.False(condition: File.Exists(path: store.FileOf(id: "future-run", name: "turn-2.json")));

        // An unrelated format-2 run in the same store still reads cleanly, and a new run id cannot collide with the format-3 directory.
        Assert.Equal(AgentRunState.Succeeded, (await StatusAsync(id: "old-v2", runs: runs)).State);
        Assert.Contains("already exists", runs.ValidateStart(cli: "claude", id: "future-run", prompt: "Go."), StringComparison.Ordinal);
        Assert.Null(@object: runs.ValidateStart(cli: "claude", id: "fresh-v2", prompt: "Go."));
    }
    [Fact]
    public async Task Newer_turn_format_refuses_even_when_summary_or_end_carries_no_format() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        scratch.Claim(id: "mixed", turn: 1, cli: "claude");
        scratch.Events(cli: "claude", id: "mixed", stream: "first", turn: 1);
        scratch.End(id: "mixed", turn: 1, reason: AgentEndReason.Exited, exitCode: 0);

        File.WriteAllText(
            path: store.FileOf(id: "mixed", name: "turn-2.json"),
            contents: """{"turn":2,"createdUtc":"2026-12-17T05:00:00Z","format":3,"writer":{"revision":"rev-turn3","checkout":"D:/worktrees/turn3"}}"""
        );
        scratch.Beat(id: "mixed", turn: 2, at: DateTimeOffset.UtcNow);

        var statusError = await Assert.ThrowsAsync<AgentStoreFormatException>(testCode: () => runs.StatusAsync(cancellationToken: Token, id: "mixed"));

        Assert.Contains("format 3", statusError.Message, StringComparison.Ordinal);
        Assert.Contains("D:/worktrees/turn3", statusError.Message, StringComparison.Ordinal);

        Assert.True(condition: (await runs.RelayAsync(cancellationToken: Token, id: "mixed", request: new AgentRelayRequest(Cli: "codex"))).Refused);
        Assert.True(condition: (await runs.SendAsync(cancellationToken: Token, id: "mixed", prompt: "Again.")).Refused);
        Assert.True(condition: (await runs.StopAsync(cancellationToken: Token, id: "mixed")).Refused);
        Assert.True(condition: (await runs.WaitAsync(cancellationToken: Token, id: "mixed", timeout: TimeSpan.FromSeconds(seconds: 1))).Refused);
        Assert.False(condition: File.Exists(path: store.FileOf(id: "mixed", name: "turn-2.end.json")));
        Assert.False(condition: File.Exists(path: store.FileOf(id: "mixed", name: "relay.json")));
    }
    [Fact]
    public async Task A_relay_chain_with_a_newer_format_leg_refuses_send_and_relay() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "leg-one") with { RelayOf = "leg-zero" }));
        Assert.True(condition: store.TryClaimTurn(id: "leg-one", turn: new AgentTurnRecord(CreatedUtc: DateTimeOffset.UtcNow, Turn: 1)));
        scratch.Events(cli: "claude", id: "leg-one", stream: "first", turn: 1);
        scratch.End(id: "leg-one", turn: 1, reason: AgentEndReason.Exited, exitCode: 0);

        Directory.CreateDirectory(path: store.RunDirectory(id: "leg-zero"));
        File.WriteAllText(
            path: store.FileOf(id: "leg-zero", name: "run.json"),
            contents: """{"id":"leg-zero","format":3,"writer":{"revision":"rev-zero","checkout":"D:/worktrees/zero"}}"""
        );

        var relay = await runs.RelayAsync(cancellationToken: Token, id: "leg-one", request: new AgentRelayRequest(Cli: "codex"));
        var send = await runs.SendAsync(cancellationToken: Token, id: "leg-one", prompt: "Continue.");

        Assert.True(condition: relay.Refused);
        Assert.True(condition: send.Refused);
        Assert.Contains("D:/worktrees/zero", relay.Refusal, StringComparison.Ordinal);
        Assert.Contains("D:/worktrees/zero", send.Refusal, StringComparison.Ordinal);
        Assert.False(condition: File.Exists(path: store.FileOf(id: "leg-one", name: "relay.json")));
        Assert.False(condition: File.Exists(path: store.FileOf(id: "leg-one", name: "turn-2.json")));
    }
    [Fact]
    public async Task Missing_run_record_under_a_newer_store_format_refuses_and_invalid_format_values_refuse() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store);

        Directory.CreateDirectory(path: store.Root);
        File.WriteAllText(
            path: Path.Combine(path1: store.Root, path2: "format"),
            contents: """{"format":3,"revision":"store-rev","checkout":"D:/worktrees/store-v3","build":"D:/builds/store-v3"}"""
        );
        Directory.CreateDirectory(path: store.RunDirectory(id: "reshaped-run"));

        var missingError = await Assert.ThrowsAsync<AgentStoreFormatException>(testCode: () => runs.StatusAsync(cancellationToken: Token, id: "reshaped-run"));

        Assert.Contains("format 3", missingError.Message, StringComparison.Ordinal);
        Assert.Contains("D:/worktrees/store-v3", missingError.Message, StringComparison.Ordinal);
        Assert.Throws<AgentStoreFormatException>(testCode: () => runs.List(running: false, cancellationToken: Token));

        foreach (var badFormat in new[] { "\"v3\"", "0" }) {
            Directory.CreateDirectory(path: store.RunDirectory(id: "bad-format"));
            File.WriteAllText(
                path: store.FileOf(id: "bad-format", name: "run.json"),
                contents: $$$"""{"id":"bad-format","format":{{{badFormat}}},"writer":{"revision":"bad-rev","checkout":"D:/worktrees/bad"}}"""
            );
            var badError = await Assert.ThrowsAsync<AgentStoreFormatException>(testCode: () => runs.StatusAsync(cancellationToken: Token, id: "bad-format"));

            Assert.Contains("unrecognized", badError.Message, StringComparison.Ordinal);
            Assert.Contains("D:/worktrees/bad", badError.Message, StringComparison.Ordinal);
            Directory.Delete(store.RunDirectory(id: "bad-format"), recursive: true);
        }
    }
    [Fact]
    public async Task Cli_verbs_refuse_newer_store_formats_with_exit_code_2_and_advice() {
        using var checkout = new GitScratchCheckout();

        checkout.Write(name: "seed.txt", text: "seed");
        _ = checkout.Commit(message: "seed");
        var store = AgentRunStore.Of(checkout: checkout.Root)!;

        Directory.CreateDirectory(path: store.RunDirectory(id: "future-run"));
        File.WriteAllText(
            path: store.FileOf(id: "future-run", name: "run.json"),
            contents: """{"id":"future-run","format":4,"writer":{"revision":"cli-rev4","checkout":"D:/worktrees/v4"}}"""
        );

        var root = CliRoot.Compose(
            description: "Format law CLI root.",
            verbs: [AgentsCommand.Create(clock: TimeProvider.System, checkout: checkout.Root)]
        );
        string[][] commands = [
            ["agents", "status", "future-run"],
            ["agents", "list"],
            ["agents", "relay", "future-run", "--cli", "codex"],
            ["agents", "stats"],
            ["agents", "prune", "--days", "0"],
        ];

        foreach (var args in commands) {
            var (exitCode, _, error) = await ConsoleCapture.RunSplitAsync(run: () => CliRoot.InvokeAsync(args: args, root: root));

            Assert.Equal(actual: exitCode, expected: CliExit.Refused);
            Assert.Contains(actualString: error, comparisonType: StringComparison.Ordinal, expectedSubstring: "format 4");
            Assert.Contains(actualString: error, comparisonType: StringComparison.Ordinal, expectedSubstring: $"format {AgentRunStore.Format}");
            Assert.Contains(actualString: error, comparisonType: StringComparison.Ordinal, expectedSubstring: "cli-rev4");
            Assert.Contains(actualString: error, comparisonType: StringComparison.Ordinal, expectedSubstring: "D:/worktrees/v4");
        }
    }
}
