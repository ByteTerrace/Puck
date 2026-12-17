using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>A run store in a temporary directory, removed with the law.</summary>
internal sealed class ScratchStore : IDisposable {
    private readonly DirectoryInfo m_root = Directory.CreateTempSubdirectory(prefix: "puck-agents-");

    public ScratchStore() { Store = new AgentRunStore(root: Path.Combine(path1: m_root.FullName, path2: "agents")); }

    public AgentRunStore Store { get; }
    /// <summary>A directory to stand for a run's worktree: no git repository, so a status reads no commits.</summary>
    public string Worktree => m_root.FullName;

    public AgentRunRecord Run(string id, string cli = "claude") => new(BaseCommit: null, Cli: cli, CreatedUtc: DateTimeOffset.UtcNow, Effort: null, Extra: [], Id: id, Machine: Environment.MachineName, Model: null, Worktree: Worktree);
    public void Dispose() {
        try { m_root.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>CONTRACT UNDER TEST: <see cref="AgentRunStore"/> writes every record once (a second writer of the same record
/// loses and leaves the first's in place, the end record included, whoever of the supervisor and <c>stop</c> comes
/// second), names runs only by safe ids, reads a turn's event stream as its complete lines only, and counts a run's turns
/// by the prompts its launchers wrote.</summary>
public sealed class AgentRunStoreLawTests {
    [Fact]
    public void A_run_is_created_once() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        Assert.False(condition: store.TryCreate(run: (scratch.Run(id: "lane", cli: "codex"))));
        Assert.Equal(expected: "claude", actual: store.Run(id: "lane")?.Cli);
        Assert.Equal(expected: ["lane"], actual: store.Ids());
    }
    [Fact]
    public void Each_turn_record_is_written_once_and_the_first_writer_keeps_it() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        Assert.True(condition: store.TryWriteTurn(id: "lane", turn: new AgentTurnRecord(CreatedUtc: DateTimeOffset.UtcNow, Detached: true, Session: null, SupervisorId: 1, SupervisorStartTicks: 10, TimeoutMinutes: null, Turn: 1)));
        Assert.False(condition: store.TryWriteTurn(id: "lane", turn: new AgentTurnRecord(CreatedUtc: DateTimeOffset.UtcNow, Detached: false, Session: "s", SupervisorId: 2, SupervisorStartTicks: 20, TimeoutMinutes: 5, Turn: 1)));
        Assert.Equal(expected: 1, actual: store.Turn(id: "lane", turn: 1)?.SupervisorId);
        Assert.True(condition: store.TryWriteProcess(id: "lane", process: new AgentProcessRecord(Executable: "first", ProcessId: 3, StartTicks: 30), turn: 1));
        Assert.False(condition: store.TryWriteProcess(id: "lane", process: new AgentProcessRecord(Executable: "second", ProcessId: 4, StartTicks: 40), turn: 1));
        Assert.Equal(expected: "first", actual: store.Process(id: "lane", turn: 1)?.Executable);
        // The supervisor saw the CLI exit just after stop recorded the turn stopped: stop's record stands.
        Assert.True(condition: store.TryWriteEnd(end: new AgentEndRecord(Detail: "stopped by puck agents stop", EndedUtc: DateTimeOffset.UtcNow, ExitCode: null, Reason: "stopped"), id: "lane", turn: 1));
        Assert.False(condition: store.TryWriteEnd(end: new AgentEndRecord(Detail: null, EndedUtc: DateTimeOffset.UtcNow, ExitCode: -1, Reason: "exited"), id: "lane", turn: 1));
        Assert.Equal(expected: "stopped", actual: store.End(id: "lane", turn: 1)?.Reason);
    }
    [Fact]
    public async Task Only_one_request_can_replace_the_same_held_relay() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var request = new AgentRelayRecord(Next: "original", Cli: "claude", Model: null, Effort: null, Note: null, TimeoutMinutes: null, Extra: [], RequestedUtc: DateTimeOffset.UtcNow);
        var hold = new AgentRelayHold(Reason: "failed", HeldUtc: DateTimeOffset.UtcNow);

        Assert.True(store.TryCreate(run: scratch.Run(id: "lane")));
        Assert.True(store.TryWriteRelay(id: "lane", relay: request));
        Assert.True(store.TryWriteRelayHold(id: "lane", hold: hold));
        var attempts = Enumerable.Range(start: 0, count: 8).Select(writer => Task.Run(
            () => store.TryWriteRelay(id: "lane", relay: request with { Next = $"next-{writer}" }, replace: hold),
            TestContext.Current.CancellationToken));
        var won = await Task.WhenAll(attempts);

        Assert.Single(won, static value => value);
        Assert.Equal($"next-{Array.IndexOf(won, true)}", store.Relay(id: "lane")?.Next);
        Assert.Null(store.RelayHold(id: "lane"));
        Assert.False(store.TryWriteRelay(id: "lane", relay: request, replace: hold));
        Assert.Contains("original", File.ReadAllText(path: store.FileOf(id: "lane", name: "relay.1.json")));
        Assert.Contains("failed", File.ReadAllText(path: store.FileOf(id: "lane", name: "relay.1.held.json")));
        Assert.False(File.Exists(path: store.FileOf(id: "lane", name: "relay.2.json")));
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
        var threads = Enumerable.Range(start: 0, count: Writers).Select(selector: writer => new Thread(start: () => {
            start.SignalAndWait();
            won[writer] = store.TryWriteEnd(end: new AgentEndRecord(Detail: $"writer {writer}", EndedUtc: DateTimeOffset.UtcNow, ExitCode: writer, Reason: "exited"), id: "lane", turn: 1);
        })).ToArray();

        foreach (var thread in threads) { thread.Start(); }
        foreach (var thread in threads) { thread.Join(); }
        Assert.Single(collection: won, predicate: static w => w);
        Assert.Equal(expected: Array.IndexOf(array: won, value: true), actual: store.End(id: "lane", turn: 1)?.ExitCode);
    }
    [Theory]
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
    public void A_run_id_is_letters_digits_and_dash_underscore_dot_starting_with_a_letter_or_digit(string id, bool valid) => Assert.Equal(expected: valid, actual: AgentRunStore.IsValidId(id: id));
    [Fact]
    public void A_run_id_is_at_most_80_characters() {
        Assert.True(condition: AgentRunStore.IsValidId(id: new string(c: 'a', count: 80)));
        Assert.False(condition: AgentRunStore.IsValidId(id: new string(c: 'a', count: 81)));
    }
    // The supervisor writes each event line then its '\n'; a reader between the two sees the line without it, and must
    // not read it yet.
    [Theory]
    [InlineData("", new string[0])]
    [InlineData("{\"a\":1}", new string[0])]
    [InlineData("{\"a\":1}\n", new[] { "{\"a\":1}" })]
    [InlineData("{\"a\":1}\n{\"b\":", new[] { "{\"a\":1}" })]
    [InlineData("{\"a\":1}\r\n{\"b\":2}\r\n", new[] { "{\"a\":1}", "{\"b\":2}" })]
    [InlineData("{\"a\":1}\n\n{\"b\":2}\n{\"c\"", new[] { "{\"a\":1}", "", "{\"b\":2}" })]
    public void Events_reads_complete_lines_only(string written, string[] read) {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        File.WriteAllText(path: store.EventsOf(id: "lane", turn: 1), contents: written);
        Assert.Equal(expected: read, actual: store.Events(id: "lane", turn: 1));
    }
    [Fact]
    public void Events_of_a_turn_that_wrote_none_is_empty() {
        using var scratch = new ScratchStore();

        Assert.True(condition: scratch.Store.TryCreate(run: scratch.Run(id: "lane")));
        Assert.Empty(collection: scratch.Store.Events(id: "lane", turn: 1));
    }
    // Events reads while the supervisor holds the stream open for writing, as `status` does on a running turn.
    [Fact]
    public void Events_reads_a_stream_its_writer_holds_open() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        using var file = new FileStream(access: FileAccess.Write, mode: FileMode.Append, path: store.EventsOf(id: "lane", turn: 1), share: (FileShare.Read | FileShare.Delete));
        using var writer = new StreamWriter(stream: file);

        writer.Write(value: "{\"a\":1}\n{\"b\"");
        writer.Flush();
        Assert.Equal(expected: ["{\"a\":1}"], actual: store.Events(id: "lane", turn: 1));
    }
    // A turn is launched once its launcher wrote its prompt, before its launch record exists; turns are counted in order,
    // so a stray later prompt past a gap is no turn.
    [Fact]
    public void LastTurn_counts_the_prompts_written_in_order() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "lane")));
        Assert.Equal(expected: 0, actual: store.LastTurn(id: "lane"));
        File.WriteAllText(path: store.PromptOf(id: "lane", turn: 1), contents: "first");
        Assert.Equal(expected: 1, actual: store.LastTurn(id: "lane"));
        File.WriteAllText(path: store.PromptOf(id: "lane", turn: 2), contents: "second");
        Assert.Equal(expected: 2, actual: store.LastTurn(id: "lane"));
        File.WriteAllText(path: store.PromptOf(id: "lane", turn: 4), contents: "past a gap");
        Assert.Equal(expected: 2, actual: store.LastTurn(id: "lane"));
        Assert.Equal(expected: 0, actual: store.LastTurn(id: "no-such-run"));
    }
    // The store's ids are its run directories that hold a run record, oldest first: the supervisors' private CLI copies
    // (.cli) and a directory a failed create left behind are no runs.
    [Fact]
    public void Ids_are_the_runs_oldest_first() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "older")));
        Thread.Sleep(millisecondsTimeout: 20);
        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "newer")));
        _ = Directory.CreateDirectory(path: Path.Combine(path1: store.Root, path2: ".cli", path3: "0-0"));
        _ = Directory.CreateDirectory(path: store.RunDirectory(id: "no-record"));
        Assert.Equal(expected: ["older", "newer"], actual: store.Ids());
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
}
