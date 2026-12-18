using System.Text.Json.Serialization;

using Puck.Abstractions.Documents;

namespace Puck.Cli.Agents;

/// <summary>How a turn ended, as its end record names it.</summary>
[JsonConverter(typeof(StrictEnumConverter<AgentEndReason>))]
public enum AgentEndReason {
    /// <summary>The turn needs a correction after verification.</summary>
    [JsonStringEnumMemberName(name: "checks-failed")] ChecksFailed,
    /// <summary>The CLI exited. Success needs exit zero and a terminal success event.</summary>
    [JsonStringEnumMemberName(name: "exited")] Exited,
    /// <summary><c>puck agents stop</c> ended the turn.</summary>
    [JsonStringEnumMemberName(name: "stopped")] Stopped,
    /// <summary>The supervisor ended the turn at its time limit.</summary>
    [JsonStringEnumMemberName(name: "timed-out")] TimedOut,
    /// <summary>The CLI never started: its supervisor did not start, or could not start it.</summary>
    [JsonStringEnumMemberName(name: "not-started")] NotStarted,
}
/// <summary>Why a run's relay did not fire.</summary>
[JsonConverter(typeof(StrictEnumConverter<AgentHoldReason>))]
public enum AgentHoldReason {
    /// <summary>A successful leg explicitly reported fresh evidence for the goal.</summary>
    [JsonStringEnumMemberName(name: "converged")] Converged,
    /// <summary>The leg failed.</summary>
    [JsonStringEnumMemberName(name: "failed")] Failed,
    /// <summary>The leg reached its time limit.</summary>
    [JsonStringEnumMemberName(name: "timed-out")] TimedOut,
    /// <summary>The provider refused the leg for its account, and the next leg would run on the same CLI.</summary>
    [JsonStringEnumMemberName(name: "exhausted")] Exhausted,
    /// <summary>The leg was stopped.</summary>
    [JsonStringEnumMemberName(name: "stopped")] Stopped,
    /// <summary>The leg's supervisor is gone and recorded no end.</summary>
    [JsonStringEnumMemberName(name: "lost")] Lost,
    /// <summary>The leg gave up on its checks.</summary>
    [JsonStringEnumMemberName(name: "checks-failed")] ChecksFailed,
    /// <summary>The relay reached its most legs.</summary>
    [JsonStringEnumMemberName(name: "max-legs")] MaxLegs,
    /// <summary>The next leg was refused before it was created.</summary>
    [JsonStringEnumMemberName(name: "not-started")] NotStarted,
}
/// <summary>Identifies the CLI build that wrote a store record, so an older reader that does not understand a newer
/// format names which checkout and revision to read it with instead of misreading it.</summary>
/// <param name="Revision">The writer's build revision (with <c>dirty:&lt;tree&gt;</c> when dirty), or
/// <see langword="null"/> when unstamped.</param>
/// <param name="Checkout">The checkout directory the writer ran from, where <c>puck</c> runs a build speaking the
/// format.</param>
/// <param name="Build">The writer's published CLI directory, source key, or build revision.</param>
public sealed record AgentStoreWriter(string? Revision = null, string? Checkout = null, string? Build = null);
/// <summary>What the store root's <c>format</c> file records: the highest format version any writer has written there,
/// and which build wrote it.</summary>
/// <param name="Format">The store format version (<see cref="AgentRunStore.Format"/>).</param>
/// <param name="Revision">The writer's build revision.</param>
/// <param name="Checkout">The writer's checkout directory.</param>
/// <param name="Build">The writer's published CLI directory, source key, or build revision.</param>
public sealed record AgentStoreFormatRecord(int Format, string? Revision = null, string? Checkout = null, string? Build = null) {
    /// <summary>Gets the writer named by this record.</summary>
    [JsonIgnore]
    public AgentStoreWriter Writer => new(Build: Build, Checkout: Checkout, Revision: Revision);
}
/// <summary>What a run is: written once when it starts and never changed.</summary>
/// <param name="Id">The run's name, unique in the store.</param>
/// <param name="Cli">The CLI.</param>
/// <param name="Worktree">The directory the agent works in.</param>
/// <param name="Model">The model asked for, or <see langword="null"/> for the CLI's default.</param>
/// <param name="Effort">The effort asked for, or <see langword="null"/> for the CLI's default.</param>
/// <param name="Extra">The further CLI arguments every turn passes.</param>
/// <param name="BaseCommit">The worktree's commit when the run started, which its commits are counted from, or
/// <see langword="null"/> outside a git worktree.</param>
/// <param name="CreatedUtc">When the run started.</param>
/// <param name="Machine">The machine it runs on.</param>
/// <param name="RelayOf">The run this one took the work over from, as the next leg of a relay; <see langword="null"/> for a
/// run that began its own work.</param>
/// <param name="Defaulted">Whether the model or effort came from the repository's defaults rather than the request.</param>
/// <param name="Format">The store format version that wrote this run, or <see langword="null"/> for unversioned runs.</param>
/// <param name="Writer">The CLI build that wrote this run.</param>
/// <param name="Owner">Parent run, if started from one.</param>
public sealed record AgentRunRecord(string Id, AgentCli Cli, string Worktree, IReadOnlyList<string> Extra, DateTimeOffset CreatedUtc, string Machine,
    string? Model = null, string? Effort = null, string? BaseCommit = null, string? RelayOf = null, bool Defaulted = false, string? Owner = null,
    int? Format = null, AgentStoreWriter? Writer = null);
/// <summary>One turn, claimed by whoever launches it before anything else of the turn is written. Its existence is the
/// turn's: a second launcher of the same turn finds it taken.</summary>
/// <param name="Turn">The one-based turn number.</param>
/// <param name="CreatedUtc">When it was claimed, on the launcher's clock.</param>
/// <param name="Session">The CLI session the turn continues, or <see langword="null"/> for the first turn.</param>
/// <param name="TimeoutMinutes">The minutes after which its supervisor stops it, or <see langword="null"/> for none.</param>
/// <param name="Format">The store format version that wrote this turn, or <see langword="null"/> for unversioned turns.</param>
/// <param name="Writer">The CLI build that wrote this turn.</param>
/// <param name="SupervisorId">Legacy format-1 supervisor process id, when stored inline in <c>turn-&lt;n&gt;.json</c>.</param>
/// <param name="SupervisorStartTicks">Legacy format-1 supervisor start ticks.</param>
/// <param name="Detached">Legacy format-1 supervisor detachment flag.</param>
/// <param name="Attempt">Turn-end check number, starting at one.</param>
public sealed record AgentTurnRecord(int Turn, DateTimeOffset CreatedUtc, string? Session = null, int? TimeoutMinutes = null, int Attempt = 1,
    int? Format = null, AgentStoreWriter? Writer = null,
    int? SupervisorId = null, long? SupervisorStartTicks = null, bool? Detached = null);
/// <summary>A turn's supervisor, written once by the launcher that started it.</summary>
/// <param name="ProcessId">The supervisor process's id.</param>
/// <param name="StartTicks">Its start time in UTC ticks, which tells it from a later process that reuses the id.</param>
/// <param name="Detached">Whether it escaped the launcher's job, so ending the launcher cannot end it.</param>
/// <param name="Build">The pinned CLI source key, or the build revision for a directly launched CLI.</param>
public sealed record AgentSupervisorRecord(int ProcessId, long StartTicks, bool Detached, string Build);
/// <summary>The agent process of a turn, written once by its supervisor when it starts.</summary>
/// <param name="ProcessId">The CLI process's id.</param>
/// <param name="StartTicks">Its start time in UTC ticks.</param>
/// <param name="Executable">The executable that was started.</param>
public sealed record AgentProcessRecord(int ProcessId, long StartTicks, string Executable);
/// <summary>How a turn ended, written once by whoever saw it end first: its supervisor, <c>puck agents stop</c>, or a launch
/// whose supervisor never started.</summary>
/// <param name="EndedUtc">When it ended.</param>
/// <param name="Reason">How it ended.</param>
/// <param name="ExitCode">The CLI's exit code, or <see langword="null"/> when it was not seen exit.</param>
/// <param name="Detail">Why, for a turn that did not simply exit.</param>
/// <param name="PeakCommitGb">The most memory the turn's processes held together, in gigabytes, where the platform
/// measures it; <see langword="null"/> otherwise.</param>
/// <param name="EndCommit">The worktree's commit when the turn ended, which bounds what the turn changed; <see langword="null"/>
/// outside a git worktree.</param>
/// <param name="Converged">An explicit leg declaration with current evidence.</param>
/// <param name="Check">Outcome of the turn-end checks.</param>
public sealed record AgentEndRecord(DateTimeOffset EndedUtc, AgentEndReason Reason, int? ExitCode = null, string? Detail = null, double? PeakCommitGb = null, string? EndCommit = null, bool Converged = false, string? Check = null);
/// <summary>What a turn's supervisor last published about its turn: the event stream folded through
/// <paramref name="Through"/>, when the last line arrived, and when the supervisor last showed it lives. A reader folds only
/// the stream's bytes after <paramref name="Through"/>, so reading a turn costs the same at its twentieth hour as at its
/// first minute.</summary>
/// <param name="BeatUtc">When the supervisor wrote this, on its clock: a heartbeat.</param>
/// <param name="LastEventUtc">When the stream's latest line arrived, or <see langword="null"/> before the first.</param>
/// <param name="Through">How many bytes of the stream <paramref name="Reading"/> folds: whole lines only.</param>
/// <param name="Reading">The stream so far.</param>
public sealed record AgentTurnSummary(DateTimeOffset BeatUtc, long Through, AgentTurnReading Reading, DateTimeOffset? LastEventUtc = null);
/// <summary>What a run's commit range changed, kept once both ends are commits: such a range never changes.</summary>
/// <param name="From">The range's first commit, excluded.</param>
/// <param name="To">Its last commit, included.</param>
/// <param name="Commits">The commits in it.</param>
/// <param name="Lines">The lines its diff inserts and deletes.</param>
public sealed record AgentChangeRecord(string From, string To, int Commits, int Lines);
/// <summary>A relay asked of a run: the CLI that takes its worktree over once its latest turn ends. Written once by whoever
/// asked; fired once, by whichever of the run's supervisor and the asker sees the turn ended first (the next leg's name is
/// fixed here, so a second firing finds it taken).</summary>
/// <param name="Next">The next leg's run name.</param>
/// <param name="Cli">The next leg's CLI.</param>
/// <param name="Model">Its model, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
/// <param name="Effort">Its effort, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
/// <param name="Note">What the asker adds to the baton, or <see langword="null"/>.</param>
/// <param name="TimeoutMinutes">When the next leg's supervisor stops it, or <see langword="null"/> for never.</param>
/// <param name="Extra">Further CLI arguments the next leg passes.</param>
/// <param name="RequestedUtc">When the relay was asked.</param>
/// <param name="Then">The legs after the next one, in order. A successful leg must commit to advance the plan.</param>
/// <param name="Cycle">Whether the plan repeats: each leg fired goes back to the end of <paramref name="Then"/>, so the relay
/// runs until a leg changes nothing or <paramref name="MaxLegs"/>.</param>
/// <param name="MaxLegs">The most legs the relay runs, the first included; <see langword="null"/> for no bound but
/// convergence.</param>
/// <param name="AfterEnd">Whether the caller asked once the turn had ended and could see the outcome. Such a request
/// fires regardless of that outcome.</param>
public sealed record AgentRelayRecord(string Next, AgentCli Cli, IReadOnlyList<string> Extra, DateTimeOffset RequestedUtc,
    string? Model = null, string? Effort = null, string? Note = null, int? TimeoutMinutes = null, IReadOnlyList<AgentLegSpec>? Then = null,
    bool Cycle = false, int? MaxLegs = null, bool AfterEnd = false);
/// <summary>Why a run's relay did not fire. Written once, by whoever held it.</summary>
/// <param name="Reason">Why.</param>
/// <param name="HeldUtc">When it was held.</param>
public sealed record AgentRelayHold(AgentHoldReason Reason, DateTimeOffset HeldUtc);
/// <summary>One leg of a relay plan: the CLI that takes the work over, and the model and effort it is asked for.</summary>
/// <param name="Cli">The CLI.</param>
/// <param name="Model">The model, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
/// <param name="Effort">The effort, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
public sealed record AgentLegSpec(AgentCli Cli, string? Model = null, string? Effort = null) {
    /// <summary>Reads a leg written <c>cli[:model[:effort]]</c>.</summary>
    /// <param name="text">The leg.</param>
    /// <returns>The leg, or <see langword="null"/> when it names no CLI.</returns>
    public static AgentLegSpec? Parse(string text) {
        var parts = text.Split(separator: ':', count: 3);

        return ((AgentCli.Named(name: parts[0]) is { } cli)
            ? new AgentLegSpec(Cli: cli, Effort: Part(index: 2), Model: Part(index: 1))
            : null);

        string? Part(int index) => (((parts.Length > index) && (parts[index].Length > 0)) ? parts[index] : null);
    }
    /// <summary>Reads every leg of a plan, or names the first that names no CLI.</summary>
    /// <param name="texts">The legs, each <c>cli[:model[:effort]]</c>.</param>
    /// <param name="legs">The legs read, in order.</param>
    /// <param name="unknown">The first leg that names no CLI, or <see langword="null"/>.</param>
    /// <returns>Whether every leg names a CLI.</returns>
    public static bool TryParseAll(IEnumerable<string> texts, out IReadOnlyList<AgentLegSpec> legs, out string? unknown) {
        List<AgentLegSpec> read = [];

        legs = read;
        unknown = null;
        foreach (var text in texts) {
            if (Parse(text: text) is not { } leg) {
                unknown = text;
                return false;
            }
            read.Add(item: leg);
        }
        return true;
    }
    /// <summary>Writes the leg as <see cref="Parse"/> reads it.</summary>
    public override string ToString() => ((Effort is not null) ? $"{Cli.Name}:{Model}:{Effort}" : ((Model is not null) ? $"{Cli.Name}:{Model}" : Cli.Name));
}
