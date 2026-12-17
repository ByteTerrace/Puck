using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>A run store in a temporary directory, removed with the law, and the records a law writes into it the way a
/// launcher, a supervisor or <c>stop</c> would.</summary>
internal sealed class ScratchStore : IDisposable {
    private readonly DirectoryInfo m_root = Directory.CreateTempSubdirectory(prefix: "puck-agents-");

    public ScratchStore() { Store = new AgentRunStore(root: Path.Combine(path1: m_root.FullName, path2: "agents")); }

    public AgentRunStore Store { get; }
    /// <summary>A directory to stand for a run's worktree: no git repository, so a status reads no commits.</summary>
    public string Worktree => m_root.FullName;

    public AgentRunRecord Run(string id, string cli = "claude", DateTimeOffset? created = null) => new(
        BaseCommit: null, Cli: AgentStreams.Cli(cli: cli), CreatedUtc: (created ?? DateTimeOffset.UtcNow), Effort: null, Extra: [], Id: id,
        Machine: Environment.MachineName, Model: null, Worktree: Worktree
    );
    /// <summary>Claims a turn as its launcher does, creating the run first if it is new, writes its prompt, and records
    /// its supervisor when one is given.</summary>
    public void Claim(string id, int turn, DateTimeOffset? at = null, string cli = "claude", string? session = null, (int Id, long Ticks)? supervisor = null) {
        if (Store.Run(id: id) is null) { Assert.True(condition: Store.TryCreate(run: Run(cli: cli, created: at, id: id))); }
        Assert.True(condition: Store.TryClaimTurn(id: id, turn: new AgentTurnRecord(CreatedUtc: (at ?? DateTimeOffset.UtcNow), Session: session, TimeoutMinutes: null, Turn: turn)));
        Assert.True(condition: Store.TryWritePrompt(id: id, prompt: $"turn {turn}", turn: turn));
        if (supervisor is var (processId, ticks)) {
            Assert.True(condition: Store.TryWriteSupervisor(id: id, supervisor: new AgentSupervisorRecord(Build: "law", Detached: true, ProcessId: processId, StartTicks: ticks), turn: turn));
        }
    }
    /// <summary>Records how a turn ended.</summary>
    public void End(string id, int turn, AgentEndReason reason, int? exitCode = null, string? detail = null, DateTimeOffset? at = null, string? endCommit = null) =>
        Assert.True(condition: Store.TryWriteEnd(end: new AgentEndRecord(Detail: detail, EndCommit: endCommit, EndedUtc: (at ?? DateTimeOffset.UtcNow), ExitCode: exitCode, Reason: reason), id: id, turn: turn));
    /// <summary>Writes a turn's event stream as its supervisor does, one recorded stream's lines, or the lines given.</summary>
    public void Events(string id, int turn, string cli, string stream) => File.WriteAllText(contents: AgentStreams.Text(cli: cli, name: stream), path: Store.EventsOf(id: id, turn: turn));
    public void Events(string id, int turn, IEnumerable<string> lines) => File.WriteAllText(contents: string.Concat(values: lines.Select(selector: static line => (line + "\n"))), path: Store.EventsOf(id: id, turn: turn));
    /// <summary>Publishes a turn's summary as its supervisor does on a beat: nothing folded yet, unless a reading is given.</summary>
    public void Beat(string id, int turn, DateTimeOffset at, DateTimeOffset? lastEvent = null, AgentTurnReading? reading = null, long through = 0) =>
        Store.WriteSummary(id: id, summary: new AgentTurnSummary(BeatUtc: at, LastEventUtc: lastEvent, Reading: (reading ?? AgentTurnReading.Empty), Through: through), turn: turn);
    public void Dispose() {
        try { m_root.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
