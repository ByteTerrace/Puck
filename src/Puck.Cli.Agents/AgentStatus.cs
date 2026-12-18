using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

using Puck.Abstractions.Documents;

namespace Puck.Cli.Agents;

/// <summary>The state of a run's latest turn.</summary>
[JsonConverter(typeof(StrictEnumConverter<AgentRunState>))]
public enum AgentRunState {
    /// <summary>No end is recorded and something shows the turn alive: its heartbeat, its supervisor, its agent, or a
    /// launch still under way.</summary>
    [JsonStringEnumMemberName(name: "running")] Running,
    /// <summary>The CLI exited after its own end-of-turn event reported success.</summary>
    [JsonStringEnumMemberName(name: "succeeded")] Succeeded,
    /// <summary>The CLI exited without reporting success, or never started.</summary>
    [JsonStringEnumMemberName(name: "failed")] Failed,
    /// <summary>The CLI exited unsuccessfully because its provider refused the turn for its account.</summary>
    [JsonStringEnumMemberName(name: "exhausted")] Exhausted,
    /// <summary>The turn was stopped.</summary>
    [JsonStringEnumMemberName(name: "stopped")] Stopped,
    /// <summary>The supervisor ended the turn at its time limit.</summary>
    [JsonStringEnumMemberName(name: "timed-out")] TimedOut,
    /// <summary>The session could not clear its checks.</summary>
    [JsonStringEnumMemberName(name: "checks-failed")] ChecksFailed,
    /// <summary>No end is recorded and nothing shows the turn alive: its supervisor is gone.</summary>
    [JsonStringEnumMemberName(name: "lost")] Lost,
}
/// <summary>What a run's latest turn is: its record, its state and what the agent last did, said and spent, and the tokens
/// the run spent so far. A brief status (a list's, a probe's) leaves out the members only a full status reads from Git and
/// the relay.</summary>
/// <param name="Id">The run's id.</param>
/// <param name="Cli">The CLI.</param>
/// <param name="State">The latest turn's state.</param>
/// <param name="Worktree">The directory the agent works in.</param>
/// <param name="Model">The model asked for, or <see langword="null"/> for the CLI's default.</param>
/// <param name="Effort">The effort asked for, or <see langword="null"/> for the CLI's default.</param>
/// <param name="Session">The CLI's session id, once a turn has named it.</param>
/// <param name="Turn">The latest turn's number; 0 while the first is being launched.</param>
/// <param name="CreatedUtc">When the run started.</param>
/// <param name="Machine">The machine it runs on.</param>
/// <param name="StartedUtc">When the latest turn was launched.</param>
/// <param name="EndedUtc">When it ended.</param>
/// <param name="ExitCode">The CLI's exit code, when it was seen exit.</param>
/// <param name="PeakCommitGb">The most memory the turn's processes held together, in gigabytes.</param>
/// <param name="Detached">Whether the turn's supervisor escaped its launcher's job.</param>
/// <param name="Events">How many events the turn's stream holds.</param>
/// <param name="QuietMinutes">How long the running turn has been quiet.</param>
/// <param name="Activity">The agent's latest step.</param>
/// <param name="Error">Why the turn did not succeed, as far as its records tell.</param>
/// <param name="Usage">The token usage the CLI reports, in its own shape.</param>
/// <param name="Tokens">The run's tokens so far by class, across its turns, as stats counts them.</param>
/// <param name="Message">The agent's latest message; clipped in a brief status.</param>
/// <param name="RelayOf">The run this one took the work over from.</param>
/// <param name="Commits">The commits the worktree gained since the run started; full status, in a git worktree.</param>
/// <param name="UncommittedFiles">The worktree's changed files; full status, in a git worktree.</param>
/// <param name="Relay">The relay the run is a leg of; full status.</param>
/// <param name="Files">Where the latest turn's logs are; full status.</param>
/// <param name="Owner">The parent run.</param>
/// <param name="Check">Outcome of the checks.</param>
/// <param name="Obligations">The hand-off ledger evaluated against the current revision.</param>
public sealed record AgentStatus(
    string Id,
    AgentCli Cli,
    AgentRunState State,
    string Worktree,
    string? Model,
    string? Effort,
    string? Session,
    int Turn,
    DateTimeOffset CreatedUtc,
    string Machine,
    DateTimeOffset? StartedUtc,
    DateTimeOffset? EndedUtc,
    int? ExitCode,
    double? PeakCommitGb,
    bool? Detached,
    int Events,
    [property: Description(description: "Minutes since the running turn's latest event, or since its launch before the first; null once it ended. It is reported, never acted on.")]
    double? QuietMinutes,
    string? Activity,
    string? Error,
    [property: Description(description: "The CLI's own usage report, in its own shape.")]
    JsonElement? Usage,
    [property: Description(description: "The run's tokens so far, across its turns, by class: fresh input, cache writes, cache reads and output (reasoning included). A class the CLI's stream does not report is null, never 0.")]
    AgentTokens Tokens,
    string? Message,
    string? RelayOf,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AgentCommit>? Commits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? UncommittedFiles = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentRelayStatus? Relay = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentStatusFiles? Files = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Owner = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Check = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AgentEvidence>? Obligations = null
);
/// <summary>One commit a run's worktree gained.</summary>
/// <param name="Commit">Its abbreviated hash.</param>
/// <param name="Subject">Its subject line.</param>
public sealed record AgentCommit(string Commit, string Subject);
/// <summary>Where a turn's records are.</summary>
/// <param name="Prompt">The turn's prompt.</param>
/// <param name="Events">The CLI's event stream.</param>
/// <param name="Stderr">The CLI's standard error.</param>
/// <param name="Supervisor">The supervisor's own log.</param>
public sealed record AgentStatusFiles(string Prompt, string Events, string Stderr, string Supervisor);
/// <summary>The relay a run is a leg of, first leg to last.</summary>
/// <param name="Legs">The legs that started, in order.</param>
/// <param name="Next">The successor asked of the last leg and not yet started, or <see langword="null"/>.</param>
/// <param name="Held">Why the last leg's relay did not fire, or <see langword="null"/>.</param>
/// <param name="Converged">Whether several legs started, none is pending, and the last explicitly converged with current evidence.</param>
public sealed record AgentRelayStatus(IReadOnlyList<AgentRelayLeg> Legs, AgentRelayNext? Next, AgentHoldReason? Held, bool Converged);
/// <summary>One leg of a relay.</summary>
/// <param name="Id">Its run id.</param>
/// <param name="Cli">Its CLI.</param>
/// <param name="State">Its latest turn's state.</param>
/// <param name="Commits">The commits it made, from its base to its recorded end; <see langword="null"/> when Git cannot say.</param>
public sealed record AgentRelayLeg(string Id, AgentCli Cli, AgentRunState State, int? Commits);
/// <summary>The successor a relay waits to start.</summary>
/// <param name="Id">Its run id, fixed when it was asked.</param>
/// <param name="Cli">Its CLI.</param>
/// <param name="Waiting">Always <see langword="true"/>: it starts when the leg before it ends.</param>
/// <param name="Then">The plan's later legs, each <c>cli[:model[:effort]]</c>.</param>
/// <param name="Cycle">Whether the plan repeats.</param>
/// <param name="MaxLegs">The most legs the relay runs, its first included.</param>
public sealed record AgentRelayNext(string Id, AgentCli Cli, bool Waiting, IReadOnlyList<string> Then, bool Cycle, int? MaxLegs);
/// <summary>An operation's answer: the run's status, or why the operation was refused.</summary>
public sealed record AgentAnswer {
    private AgentAnswer(AgentStatus? status, string? refusal) {
        Status = status;
        Refusal = refusal;
    }

    /// <summary>Gets the run's status, or <see langword="null"/> when the operation was refused.</summary>
    public AgentStatus? Status { get; }
    /// <summary>Gets why the operation was refused, or <see langword="null"/>.</summary>
    public string? Refusal { get; }
    /// <summary>Gets whether the operation was refused.</summary>
    [MemberNotNullWhen(returnValue: true, member: nameof(Refusal))]
    [MemberNotNullWhen(returnValue: false, member: nameof(Status))]
    public bool Refused => (Refusal is not null);

    /// <summary>An answer with the run's status.</summary>
    /// <param name="status">The status.</param>
    /// <returns>The answer.</returns>
    public static AgentAnswer Of(AgentStatus status) => new(refusal: null, status: status);
    /// <summary>A refusal.</summary>
    /// <param name="why">Why the operation was refused.</param>
    /// <returns>The answer.</returns>
    public static AgentAnswer Refuse(string why) => new(refusal: why, status: null);
}
