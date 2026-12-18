using System.Text;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="AgentRunStore"/> writes every record once (a second writer of the same record
/// loses and leaves the first's in place, the end record included, whoever of the supervisor and <c>stop</c> comes
/// second), names runs only by safe ids, counts a run's turns by the claims its launchers wrote, lists its runs oldest
/// first, and reads a record torn by a crash as absent; and <see cref="AgentEventStream"/> folds a turn's stream from any
/// byte it left off at, its complete lines only, so a reader resuming from the supervisor's summary reads exactly what a
/// reader of the whole stream reads.</summary>
public sealed class AgentRunStoreLawTests {
    private static AgentTurnRecord Claim(int turn, string? session = null) => new(CreatedUtc: DateTimeOffset.UtcNow, Session: session, TimeoutMinutes: null, Turn: turn);

    [Fact]
    public void A_record_that_names_a_different_directory_is_no_run() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "original")));
        Directory.Move(sourceDirName: store.RunDirectory(id: "original"), destDirName: store.RunDirectory(id: "copy"));

        Assert.Null(@object: store.Run(id: "copy"));
        Assert.Empty(collection: store.Runs());
    }
    [Fact]
    public void Incomplete_records_cannot_supply_a_default_end_reason_or_hide_a_stream() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        scratch.Claim(cli: "codex", id: "lane", turn: 1);
        scratch.Events(cli: "codex", id: "lane", stream: "first", turn: 1);
        File.WriteAllText(path: store.FileOf(id: "lane", name: "turn-1.end.json"), contents: """{"endedUtc":"2026-01-01T00:00:00Z"}""");
        File.WriteAllText(path: store.FileOf(id: "lane", name: "turn-1.summary.json"), contents: """{"beatUtc":"2026-01-01T00:00:00Z","through":99999}""");

        Assert.Null(@object: store.End(id: "lane", turn: 1));
        Assert.Null(@object: store.Summary(id: "lane", turn: 1));
        var runs = new AgentRuns(clock: TimeProvider.System, store: store);

        Assert.Equal(AgentStreams.CodexSession, Assert.Single(collection: runs.List(cancellationToken: TestContext.Current.CancellationToken, running: true)).Session);
    }
    [Fact]
    public void A_run_is_created_once() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        Assert.False(condition: store.TryCreate(run: scratch.Run(cli: "codex", id: "lane")));
        Assert.Equal(expected: AgentCli.Claude, actual: store.Run(id: "lane")?.Cli);
        Assert.Equal(expected: ["lane"], actual: store.Runs().Select(selector: static run => run.Id));
    }
    [Fact]
    public void Each_turn_record_is_written_once_and_the_first_writer_keeps_it() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        Assert.True(condition: store.TryClaimTurn(id: "lane", turn: Claim(turn: 1)));
        Assert.False(condition: store.TryClaimTurn(id: "lane", turn: Claim(session: "s", turn: 1)));
        Assert.Null(@object: store.Turn(id: "lane", turn: 1)?.Session);
        Assert.True(condition: store.TryWritePrompt(id: "lane", prompt: "first", turn: 1));
        Assert.False(condition: store.TryWritePrompt(id: "lane", prompt: "second", turn: 1));
        Assert.Equal(expected: "first", actual: File.ReadAllText(path: store.PromptOf(id: "lane", turn: 1)));
        Assert.True(condition: store.TryWriteSupervisor(id: "lane", supervisor: new AgentSupervisorRecord(Build: "b", Detached: true, ProcessId: 1, StartTicks: 10), turn: 1));
        Assert.False(condition: store.TryWriteSupervisor(id: "lane", supervisor: new AgentSupervisorRecord(Build: "b", Detached: false, ProcessId: 2, StartTicks: 20), turn: 1));
        Assert.Equal(expected: 1, actual: store.Supervisor(id: "lane", turn: 1)?.ProcessId);
        Assert.True(condition: store.TryWriteProcess(id: "lane", process: new AgentProcessRecord(Executable: "first", ProcessId: 3, StartTicks: 30), turn: 1));
        Assert.False(condition: store.TryWriteProcess(id: "lane", process: new AgentProcessRecord(Executable: "second", ProcessId: 4, StartTicks: 40), turn: 1));
        Assert.Equal(expected: "first", actual: store.Process(id: "lane", turn: 1)?.Executable);
        // The supervisor saw the CLI exit just after stop recorded the turn stopped: stop's record stands.
        Assert.True(condition: store.TryWriteEnd(end: new AgentEndRecord(Detail: "stopped by puck agents stop", EndedUtc: DateTimeOffset.UtcNow, ExitCode: null, Reason: AgentEndReason.Stopped), id: "lane", turn: 1));
        Assert.False(condition: store.TryWriteEnd(end: new AgentEndRecord(Detail: null, EndedUtc: DateTimeOffset.UtcNow, ExitCode: -1, Reason: AgentEndReason.Exited), id: "lane", turn: 1));
        Assert.Equal(expected: AgentEndReason.Stopped, actual: store.End(id: "lane", turn: 1)?.Reason);
    }
    // Records keep their reasons and states by name: the strict names read back, and a number or an unknown name reads as
    // no record at all.
    [Theory]
    [InlineData("\"stopped\"", true)]
    [InlineData("\"timed-out\"", true)]
    [InlineData("\"not-started\"", true)]
    [InlineData("\"TimedOut\"", false)]
    [InlineData("1", false)]
    public void An_end_reason_is_read_only_by_its_name(string reason, bool read) {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        File.WriteAllText(path: store.FileOf(id: "lane", name: "turn-1.end.json"), contents: $$"""{"endedUtc":"2026-01-01T00:00:00+00:00","reason":{{reason}}}""");
        Assert.Equal(expected: read, actual: (store.End(id: "lane", turn: 1) is not null));
    }
    [InlineData("\"claude\"", true)]
    [InlineData("\"unknown\"", false)]
    [InlineData("1", false)]
    [InlineData("{}", false)]
    [InlineData("[]", false)]
    [InlineData("true", false)]
    [Theory]
    public void A_run_CLI_is_read_only_as_a_known_CLI_name(string cli, bool read) {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        File.WriteAllText(
            path: store.FileOf(id: "lane", name: "run.json"),
            contents: $$"""{"id":"lane","cli":{{cli}},"worktree":"w","extra":[],"createdUtc":"2026-01-01T00:00:00+00:00","machine":"m"}"""
        );
        Assert.Equal(expected: read, actual: (store.Run(id: "lane") is not null));
        if (!read) { Assert.Empty(collection: store.Runs()); }
    }
    [Fact]
    public async Task Only_one_request_can_replace_the_same_held_relay() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var request = new AgentRelayRecord(Cli: AgentCli.Claude, Effort: null, Extra: [], Model: null, Next: "original", Note: null, RequestedUtc: DateTimeOffset.UtcNow, TimeoutMinutes: null);
        var hold = new AgentRelayHold(HeldUtc: DateTimeOffset.UtcNow, Reason: AgentHoldReason.Failed);

        scratch.Claim(id: "lane", turn: 1);
        StandInLauncher.End(id: "lane", store: store, stream: "failed");
        Assert.True(condition: store.TryWriteRelay(id: "lane", relay: request));
        Assert.True(condition: store.TryWriteRelayHold(hold: hold, id: "lane"));
        var token = TestContext.Current.CancellationToken;
        var attempts = Enumerable.Range(count: 8, start: 0).Select(selector: writer => Task.Run(async () => {
            var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);
            var answer = await runs.RelayAsync(id: "lane", request: new AgentRelayRequest(Cli: "claude", Id: $"next-{writer}"), cancellationToken: token);

            return !answer.Refused;
        }, token));
        var won = await Task.WhenAll(tasks: attempts);

        Assert.Single(collection: won, predicate: static value => value);
        Assert.Equal($"next-{Array.IndexOf(array: won, value: true)}", store.Relay(id: "lane")?.Next);
        Assert.Null(@object: store.RelayHold(id: "lane"));
        Assert.Equal(2, store.Runs().Count);
        Assert.Contains("original", File.ReadAllText(path: store.FileOf(id: "lane", name: "relay.1.json")));
        Assert.Contains("\"failed\"", File.ReadAllText(path: store.FileOf(id: "lane", name: "relay.1.held.json")));
        Assert.False(condition: File.Exists(path: store.FileOf(id: "lane", name: "relay.2.json")));
    }
    // Writers racing for one end record: exactly one wins, and the record is the winner's.
    [Fact]
    public void Racing_end_writers_leave_exactly_one_winner() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        const int Writers = 16;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        using var start = new Barrier(participantCount: Writers);
        var won = new bool[Writers];

        // Threads of their own, so every writer reaches the barrier however few pool threads there are.
        var threads = Enumerable.Range(count: Writers, start: 0).Select(selector: writer => new Thread(start: () => {
            start.SignalAndWait();
            won[writer] = store.TryWriteEnd(end: new AgentEndRecord(Detail: $"writer {writer}", EndedUtc: DateTimeOffset.UtcNow, ExitCode: writer, Reason: AgentEndReason.Exited), id: "lane", turn: 1);
        })).ToArray();

        foreach (var thread in threads) { thread.Start(); }
        foreach (var thread in threads) { thread.Join(); }
        Assert.Single(collection: won, predicate: static w => w);
        Assert.Equal(expected: Array.IndexOf(array: won, value: true), actual: store.End(id: "lane", turn: 1)?.ExitCode);
    }
    [InlineData("a", true)]
    [InlineData("agents-tests", true)]
    [InlineData("claude-20261216-235334-2", true)]
    [InlineData("v1.2_b", true)]
    [InlineData("0lane", true)]
    [InlineData("", false)]
    [InlineData("-lane", false)]
    [InlineData(".lane", false)]
    [InlineData("_lane", false)]
    [InlineData("..", false)]
    [InlineData("a/b", false)]
    [InlineData("a\\b", false)]
    [InlineData("a b", false)]
    [InlineData("a:b", false)]
    [InlineData("lané", false)]
    [Theory]
    public void A_run_id_is_letters_digits_and_dash_underscore_dot_starting_with_a_letter_or_digit(string id, bool valid) => Assert.Equal(expected: valid, actual: AgentRunStore.IsValidId(id: id));
    [Fact]
    public void A_run_id_is_at_most_80_characters() {
        Assert.True(condition: AgentRunStore.IsValidId(id: new string(c: 'a', count: 80)));
        Assert.False(condition: AgentRunStore.IsValidId(id: new string(c: 'a', count: 81)));
    }
    // The supervisor writes each event line then its '\n'; a reader between the two sees the line without it, and must not
    // read it yet. Folding counts each complete JSON object line as an event, and stops after the last '\n'.
    [Theory]
    [InlineData("", 0, 0)]
    [InlineData("{\"a\":1}", 0, 0)]
    [InlineData("{\"a\":1}\n", 1, 8)]
    [InlineData("{\"a\":1}\n{\"b\":", 1, 8)]
    [InlineData("{\"a\":1}\r\n{\"b\":2}\r\n", 2, 18)]
    [InlineData("{\"a\":1}\n\n{\"b\":2}\n{\"c\"", 2, 17)]
    [InlineData("{\"a\":1} trailing\nnot json\n[1]\n", 0, 30)]
    public void A_stream_folds_its_complete_lines_only(string written, int events, long through) {
        using var scratch = new ScratchStore();
        var path = Path.Combine(path1: scratch.Worktree, path2: "stream.jsonl");

        File.WriteAllText(contents: written, path: path);
        var (reading, folded) = AgentEventStream.Fold(cli: AgentCli.Claude, path: path, reading: AgentTurnReading.Empty, through: 0);

        Assert.Equal(expected: (events, through), actual: (reading.Events, folded));
    }
    [Fact]
    public void A_stream_that_was_never_written_folds_to_its_start() =>
        Assert.Equal(expected: (AgentTurnReading.Empty, 0L), actual: AgentEventStream.Fold(cli: AgentCli.Claude, path: Path.Combine(path1: Path.GetTempPath(), path2: $"{Guid.NewGuid():N}.jsonl"), reading: AgentTurnReading.Empty, through: 0));
    // A reader that resumes from any line a fold stopped at, and folds the rest, reads what a reader of the whole stream
    // reads: the summary a supervisor publishes is such a stop, so a status costs the stream's tail, never its length.
    [Theory]
    [InlineData("claude", "first")]
    [InlineData("claude", "stopped")]
    [InlineData("codex", "first")]
    [InlineData("codex", "failed")]
    [InlineData("agy", "first")]
    [InlineData("agy", "resumed")]
    public void A_fold_resumed_from_any_line_reads_what_a_whole_fold_reads(string cli, string name) {
        using var scratch = new ScratchStore();
        var path = Path.Combine(path1: scratch.Worktree, path2: "stream.jsonl");
        var lines = AgentStreams.Lines(cli: cli, name: name);
        var reader = AgentStreams.Cli(cli: cli);

        File.WriteAllText(path: path, contents: AgentStreams.Text(cli: cli, name: name));
        var whole = AgentEventStream.Fold(cli: reader, path: path, reading: AgentTurnReading.Empty, through: 0);

        Assert.Equal(expected: Shape(reading: reader.Read(lines: lines)), actual: Shape(reading: whole.Reading));
        for (var split = 0; (split <= lines.Length); split++) {
            var head = reader.Read(lines: lines[..split]);
            var offset = lines[..split].Sum(selector: static line => (Encoding.UTF8.GetByteCount(s: line) + 1L));
            var resumed = AgentEventStream.Fold(cli: reader, path: path, reading: head, through: offset);

            Assert.Equal(expected: (Shape(reading: whole.Reading), whole.Through), actual: (Shape(reading: resumed.Reading), resumed.Through));
        }
    }
    // A reader resuming from a summary never rereads what the summary covers: what lies before its offset could be
    // anything, and the reading is the summary's extended by the lines after it.
    [Fact]
    public void A_status_reads_a_turn_from_its_summary_and_the_lines_after_it() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);
        var lines = AgentStreams.Lines(cli: "codex", name: "first");
        var covered = AgentCli.Codex.Read(lines: lines[..^1]);
        var junk = new string(c: '#', count: 4096);

        scratch.Claim(cli: "codex", id: "lane", turn: 1);
        // The summary stands for the first lines; the bytes it covers are not those lines, so a reader that reread them
        // would count none of them.
        File.WriteAllText(path: scratch.Store.EventsOf(id: "lane", turn: 1), contents: $"{junk}\n{lines[^1]}\n");
        scratch.Beat(at: DateTimeOffset.UtcNow, id: "lane", reading: covered, through: (junk.Length + 1), turn: 1);
        scratch.End(exitCode: 0, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        var status = Assert.Single(collection: runs.List(cancellationToken: TestContext.Current.CancellationToken, running: false));

        Assert.Equal(expected: lines.Length, actual: status.Events);
        Assert.Equal(expected: AgentRunState.Succeeded, actual: status.State);
        Assert.Equal(expected: AgentStreams.CodexSession, actual: status.Session);
    }
    // A summary torn by a crash reads as absent, and the reader folds the whole stream instead.
    [Fact]
    public void A_torn_summary_reads_as_absent_and_the_stream_is_read_whole() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(cli: "codex", id: "lane", turn: 1);
        scratch.Events(cli: "codex", id: "lane", stream: "first", turn: 1);
        File.WriteAllText(path: scratch.Store.FileOf(id: "lane", name: "turn-1.summary.json"), contents: "{\"beatUtc\":");
        scratch.End(exitCode: 0, id: "lane", reason: AgentEndReason.Exited, turn: 1);
        Assert.Null(@object: scratch.Store.Summary(id: "lane", turn: 1));
        Assert.Equal(expected: AgentRunState.Succeeded, actual: Assert.Single(collection: runs.List(cancellationToken: TestContext.Current.CancellationToken, running: false)).State);
    }
    // A turn is launched once its launcher claimed it, before its prompt and supervisor exist; turns are counted in order,
    // so a stray later claim past a gap is no turn.
    [Fact]
    public void LastTurn_counts_the_claims_written_in_order() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        Assert.Equal(expected: 0, actual: store.LastTurn(id: "lane"));
        Assert.True(condition: store.TryClaimTurn(id: "lane", turn: Claim(turn: 1)));
        Assert.Equal(expected: 1, actual: store.LastTurn(id: "lane"));
        Assert.True(condition: store.TryClaimTurn(id: "lane", turn: Claim(turn: 2)));
        Assert.Equal(expected: 2, actual: store.LastTurn(id: "lane"));
        Assert.True(condition: store.TryClaimTurn(id: "lane", turn: Claim(turn: 4)));
        Assert.Equal(expected: 2, actual: store.LastTurn(id: "lane"));
        Assert.Equal(expected: 0, actual: store.LastTurn(id: "no-such-run"));
    }
    // The store's runs are its run directories that hold a run record, oldest first by the record's own time: the
    // store's hidden directories and a directory a failed create left behind are no runs.
    [Fact]
    public void Runs_are_listed_oldest_first() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var now = DateTimeOffset.UtcNow;

        Assert.True(condition: store.TryCreate(run: scratch.Run(created: now, id: "newer")));
        Assert.True(condition: store.TryCreate(run: scratch.Run(created: now.AddMinutes(minutes: -1), id: "older")));
        _ = Directory.CreateDirectory(path: Path.Combine(path1: store.Root, path2: ".hidden"));
        _ = Directory.CreateDirectory(path: store.RunDirectory(id: "no-record"));
        Assert.Equal(expected: ["older", "newer"], actual: store.Runs().Select(selector: static run => run.Id));
    }
    // A record that is not whole JSON reads as absent rather than throwing at whoever reads the run.
    [Fact]
    public void A_torn_record_reads_as_absent() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        File.WriteAllText(path: store.FileOf(id: "lane", name: "turn-1.end.json"), contents: "{\"reason\":");
        Assert.Null(@object: store.End(id: "lane", turn: 1));
        Assert.Null(@object: store.Run(id: "no-such-run"));
    }
    [Fact]
    public void Tail_drops_a_partial_first_line_when_seeking_into_a_long_log() {
        using var scratch = new ScratchStore();
        var path = Path.Combine(path1: scratch.Worktree, path2: "long.log");

        File.WriteAllText(path: path, contents: $"{new string(c: 'a', count: 80_000)}\nlast complaint\n");
        Assert.Equal(expected: "last complaint", actual: AgentEventStream.Tail(path: path));
    }

    // A reading with its usage as text, so two readings compare by value.
    private static (string? Session, bool Finished, bool Succeeded, string? Message, string? Error, string? Usage, int Events, string? Activity, string? Model, string? Exhausted) Shape(AgentTurnReading reading) =>
        (reading.Session, reading.Finished, reading.Succeeded, reading.Message, reading.Error, reading.Usage?.GetRawText(), reading.Events, reading.Activity, reading.Model, reading.Exhausted);
}
