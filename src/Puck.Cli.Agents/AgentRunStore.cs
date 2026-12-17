using System.Text.Json;
using System.Text.Json.Serialization;

using Puck.Confinement;

namespace Puck.Cli.Agents;

/// <summary>What a run is: written once when it starts and never changed.</summary>
/// <param name="Id">The run's name, unique in the store.</param>
/// <param name="Cli">The CLI's <see cref="AgentCli.Name"/>.</param>
/// <param name="Worktree">The directory the agent works in.</param>
/// <param name="Model">The model asked for, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
/// <param name="Effort">The effort asked for, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
/// <param name="Extra">The further CLI arguments every turn passes.</param>
/// <param name="BaseCommit">The worktree's commit when the run started, which its commits are counted from, or
/// <see langword="null"/> outside a git worktree.</param>
/// <param name="CreatedUtc">When the run started.</param>
/// <param name="Machine">The machine it runs on.</param>
/// <param name="RelayOf">The run this one took the work over from, as the next leg of a relay; <see langword="null"/> for a
/// run that began its own work.</param>
/// <param name="Defaulted">Whether the model or effort came from the repository's defaults rather than the request.</param>
public sealed record AgentRunRecord(string Id, string Cli, string Worktree, string? Model, string? Effort, IReadOnlyList<string> Extra, string? BaseCommit, DateTimeOffset CreatedUtc, string Machine, string? RelayOf = null, bool Defaulted = false);

/// <summary>A relay asked of a run: the CLI that takes its worktree over once its latest turn ends. Written once, by whoever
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
/// <param name="WhenChanged">Whether a successful leg needs a commit to advance the plan.</param>
/// <param name="AfterEnd">Whether the caller asked once the turn had ended and could see the outcome. Such a request
/// fires regardless of that outcome.</param>
public sealed record AgentRelayRecord(string Next, string Cli, string? Model, string? Effort, string? Note, int? TimeoutMinutes, IReadOnlyList<string> Extra, DateTimeOffset RequestedUtc, IReadOnlyList<AgentLegSpec>? Then = null, bool Cycle = false, int? MaxLegs = null, bool WhenChanged = false, bool AfterEnd = false);

/// <summary>One leg of a relay plan: the CLI that takes the work over, and the model and effort it is asked for.</summary>
/// <param name="Cli">The CLI's name.</param>
/// <param name="Model">The model, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
/// <param name="Effort">The effort, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
public sealed record AgentLegSpec(string Cli, string? Model = null, string? Effort = null) {
    /// <summary>Reads a leg written <c>cli[:model[:effort]]</c>.</summary>
    /// <param name="text">The leg.</param>
    /// <returns>The leg, or <see langword="null"/> when it names no CLI.</returns>
    public static AgentLegSpec? Parse(string text) {
        var parts = text.Split(separator: ':', count: 3);

        return ((AgentCli.Named(name: parts[0]) is { } cli)
            ? new AgentLegSpec(Cli: cli.Name, Effort: ((parts.Length > 2) && (parts[2].Length > 0) ? parts[2] : null), Model: ((parts.Length > 1) && (parts[1].Length > 0) ? parts[1] : null))
            : null);
    }
    /// <summary>Writes the leg as <see cref="Parse"/> reads it.</summary>
    public override string ToString() => ((Effort is not null) ? $"{Cli}:{Model}:{Effort}" : ((Model is not null) ? $"{Cli}:{Model}" : Cli));
}

/// <summary>Why a run's relay did not fire. Written once, by whoever held it.</summary>
/// <param name="Reason"><c>converged</c>; the leg's own end, <c>failed</c>, <c>timed-out</c>, <c>exhausted</c>,
/// <c>stopped</c> or <c>lost</c>; <c>unknown-commits</c> when Git cannot establish the count; <c>max-legs</c>; or
/// <c>not-started</c> when the next leg was refused before it was created.</param>
/// <param name="HeldUtc">When it was held.</param>
public sealed record AgentRelayHold(string Reason, DateTimeOffset HeldUtc);

/// <summary>One turn's launch, written once by whoever launched it.</summary>
/// <param name="Turn">The one-based turn number.</param>
/// <param name="CreatedUtc">When it was launched.</param>
/// <param name="Session">The CLI session the turn continues, or <see langword="null"/> for the first turn.</param>
/// <param name="TimeoutMinutes">The minutes after which its supervisor stops it, or <see langword="null"/> for none.</param>
/// <param name="SupervisorId">The supervisor process's id.</param>
/// <param name="SupervisorStartTicks">The supervisor process's start time in UTC ticks, which tells it from a later
/// process that reuses the id.</param>
/// <param name="Detached">Whether the supervisor escaped the launcher's job, so ending the launcher cannot end it.</param>
public sealed record AgentTurnRecord(int Turn, DateTimeOffset CreatedUtc, string? Session, int? TimeoutMinutes, int SupervisorId, long SupervisorStartTicks, bool Detached);

/// <summary>The agent process of a turn, written once by its supervisor when it starts.</summary>
/// <param name="ProcessId">The CLI process's id.</param>
/// <param name="StartTicks">Its start time in UTC ticks.</param>
/// <param name="Executable">The executable that was started.</param>
public sealed record AgentProcessRecord(int ProcessId, long StartTicks, string Executable);

/// <summary>How a turn ended, written once by whoever saw it end first: its supervisor, or <c>puck agents stop</c>.</summary>
/// <param name="EndedUtc">When it ended.</param>
/// <param name="Reason"><c>exited</c>, <c>stopped</c>, <c>timed-out</c> or <c>not-started</c>.</param>
/// <param name="ExitCode">The CLI's exit code, or <see langword="null"/> when it was not seen exit.</param>
/// <param name="Detail">Why, for a turn that did not simply exit.</param>
/// <param name="PeakCommitGb">The most memory the turn's processes held together, in gigabytes, where the platform
/// measures it; <see langword="null"/> otherwise.</param>
/// <param name="EndCommit">The worktree's commit when the turn ended, which bounds what the turn changed; <see langword="null"/>
/// outside a git worktree, or when it was not read.</param>
public sealed record AgentEndRecord(DateTimeOffset EndedUtc, string Reason, int? ExitCode, string? Detail, double? PeakCommitGb = null, string? EndCommit = null);

/// <summary>
/// The store of agent runs every worktree of a repository shares: one directory per run under the main checkout's
/// <c>.claude/agents</c>, beside the shared leases, so any agent in any worktree, and any later session, finds a run by
/// its id. Run and turn records are published atomically by the launcher, the process record by the supervisor, and
/// the end record by whichever of the supervisor and <c>stop</c> comes first. A held relay can be replaced, keeping
/// the previous request and hold under numbered names.
/// </summary>
public sealed class AgentRunStore {
    /// <summary>The store's directory under the main checkout.</summary>
    public static readonly string DirectoryUnderCheckout = Path.Combine(path1: ".claude", path2: "agents");

    internal static readonly JsonSerializerOptions Json = new(defaults: JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Opens the store in <paramref name="root"/>.</summary>
    /// <param name="root">The store's directory.</param>
    public AgentRunStore(string root) { Root = root; }

    /// <summary>Gets the store's directory.</summary>
    public string Root { get; }

    /// <summary>Opens the store of the repository <paramref name="checkout"/> is a worktree of.</summary>
    /// <param name="checkout">Any directory in any worktree of the repository.</param>
    /// <returns>The store, or <see langword="null"/> when <paramref name="checkout"/> is in no git repository.</returns>
    public static AgentRunStore? Of(string checkout) => (CliGit.TryResolveMainCheckout(mainCheckout: out var main, repository: checkout) ? new AgentRunStore(root: Path.GetFullPath(path: Path.Combine(path1: main, path2: DirectoryUnderCheckout))) : null);
    /// <summary>The directory of the run <paramref name="id"/>.</summary>
    public string RunDirectory(string id) => Path.Combine(path1: Root, path2: id);
    /// <summary>The path of one of a run's files.</summary>
    public string FileOf(string id, string name) => Path.Combine(path1: RunDirectory(id: id), path2: name);
    /// <summary>The prompt file of a turn.</summary>
    public string PromptOf(string id, int turn) => FileOf(id: id, name: $"turn-{turn}.prompt.md");
    /// <summary>The event stream of a turn: the CLI's standard output, one event a line.</summary>
    public string EventsOf(string id, int turn) => FileOf(id: id, name: $"turn-{turn}.events.jsonl");
    /// <summary>The CLI's standard error for a turn.</summary>
    public string ErrorsOf(string id, int turn) => FileOf(id: id, name: $"turn-{turn}.stderr.log");
    /// <summary>The file a turn's supervisor touches while it runs.</summary>
    public string HeartbeatOf(string id, int turn) => FileOf(id: id, name: $"turn-{turn}.heartbeat");
    /// <summary>When a turn's supervisor last showed it was alive, or <see langword="null"/> when it never did.</summary>
    public DateTimeOffset? Heartbeat(string id, int turn) {
        var path = HeartbeatOf(id: id, turn: turn);

        return (File.Exists(path: path) ? new DateTimeOffset(dateTime: File.GetLastWriteTimeUtc(path: path), offset: TimeSpan.Zero) : null);
    }
    /// <summary>Records that a turn's supervisor is alive at <paramref name="at"/>; only the supervisor writes it.</summary>
    public void Beat(string id, int turn, DateTimeOffset at) {
        try {
            File.WriteAllText(contents: at.ToString(format: "O", formatProvider: System.Globalization.CultureInfo.InvariantCulture), path: HeartbeatOf(id: id, turn: turn));
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            // A missed beat only shortens how long a sandboxed reader trusts the turn; the next one restores it.
        }
    }
    /// <summary>The supervisor's own log for a turn.</summary>
    public string SupervisorLogOf(string id, int turn) => FileOf(id: id, name: $"turn-{turn}.supervisor.log");

    /// <summary>Whether <paramref name="id"/> can name a run: letters, digits, '-', '_' and '.', starting with a letter or
    /// digit, at most 80 characters.</summary>
    public static bool IsValidId(string id) => ((id.Length is > 0 and <= 80) && char.IsAsciiLetterOrDigit(c: id[0]) && id.All(predicate: static c => (char.IsAsciiLetterOrDigit(c: c) || c is '-' or '_' or '.')));
    /// <summary>The ids of every run in the store, oldest first.</summary>
    public IReadOnlyList<string> Ids() => (Directory.Exists(path: Root)
        ? [.. new DirectoryInfo(path: Root).EnumerateDirectories().Where(predicate: static directory => File.Exists(path: Path.Combine(path1: directory.FullName, path2: "run.json"))).OrderBy(keySelector: static directory => directory.CreationTimeUtc).Select(selector: static directory => directory.Name)]
        : []);
    /// <summary>Creates a run's directory and writes its record, refusing an id already taken.</summary>
    /// <param name="run">The run.</param>
    /// <returns>Whether it was created; <see langword="false"/> when the id is taken.</returns>
    public bool TryCreate(AgentRunRecord run) {
        var directory = RunDirectory(id: run.Id);

        if (Directory.Exists(path: directory)) { return false; }
        Directory.CreateDirectory(path: directory);
        return TryWriteOnce(path: FileOf(id: run.Id, name: "run.json"), value: run);
    }
    /// <summary>Reads a run's record.</summary>
    public AgentRunRecord? Run(string id) => (IsValidId(id: id) ? Read<AgentRunRecord>(path: FileOf(id: id, name: "run.json")) : null);
    /// <summary>The highest turn launched so far, or 0. A turn is launched once its prompt is written, the first thing its
    /// launcher writes and the one it writes exclusively, so a turn being launched, or one whose supervisor never started,
    /// is the run's latest turn before its launch record is written.</summary>
    public int LastTurn(string id) {
        var turn = 0;

        while (File.Exists(path: PromptOf(id: id, turn: (turn + 1)))) { turn++; }
        return turn;
    }
    /// <summary>Reads the relay asked of a run, or <see langword="null"/> when none was.</summary>
    public AgentRelayRecord? Relay(string id) => Read<AgentRelayRecord>(path: FileOf(id: id, name: "relay.json"));
    /// <summary>Reads why a run's relay was held, or <see langword="null"/> when it was not.</summary>
    public AgentRelayHold? RelayHold(string id) => Read<AgentRelayHold>(path: FileOf(id: id, name: "relay.held.json"));
    /// <summary>Records once why a run's relay was held.</summary>
    public bool TryWriteRelayHold(string id, AgentRelayHold hold) => TryWriteOnce(path: FileOf(id: id, name: "relay.held.json"), value: hold);
    /// <summary>Writes the relay asked of a run, once. A retry may replace only the hold it observed.</summary>
    /// <returns>Whether this call wrote it.</returns>
    public bool TryWriteRelay(string id, AgentRelayRecord relay, AgentRelayHold? replace = null) {
        var path = FileOf(id: id, name: "relay.json");

        if (replace is null) { return TryWriteOnce(path: path, value: relay); }
        // Serialize retries across processes. Keep relay.json present throughout so a fresh request cannot
        // claim the run between archiving the old request and publishing its replacement.
        FileStream gate;

        try {
            gate = new FileStream(path: FileOf(id: id, name: "relay.lock"), mode: FileMode.OpenOrCreate, access: FileAccess.ReadWrite, share: FileShare.None, bufferSize: 1, options: FileOptions.DeleteOnClose);
        } catch (IOException) {
            return false;
        }
        using (gate) {
            if (RelayHold(id: id) != replace) { return false; }
            using var pending = AtomicFile.StageAllText(contents: JsonSerializer.Serialize(options: Json, value: relay), path: path);
            var index = 1;

            while (File.Exists(path: FileOf(id: id, name: $"relay.{index}.json"))) { index++; }
            File.Copy(sourceFileName: path, destFileName: FileOf(id: id, name: $"relay.{index}.json"));
            pending.Commit();
            File.Move(destFileName: FileOf(id: id, name: $"relay.{index}.held.json"), sourceFileName: FileOf(id: id, name: "relay.held.json"));
            return true;
        }
    }
    /// <summary>Reads a turn's launch record.</summary>
    public AgentTurnRecord? Turn(string id, int turn) => Read<AgentTurnRecord>(path: FileOf(id: id, name: $"turn-{turn}.json"));
    /// <summary>Reads a turn's process record.</summary>
    public AgentProcessRecord? Process(string id, int turn) => Read<AgentProcessRecord>(path: FileOf(id: id, name: $"turn-{turn}.process.json"));
    /// <summary>Reads a turn's end record.</summary>
    public AgentEndRecord? End(string id, int turn) => Read<AgentEndRecord>(path: FileOf(id: id, name: $"turn-{turn}.end.json"));
    /// <summary>Writes a turn's launch record once.</summary>
    public bool TryWriteTurn(string id, AgentTurnRecord turn) => TryWriteOnce(path: FileOf(id: id, name: $"turn-{turn.Turn}.json"), value: turn);
    /// <summary>Writes a turn's process record once.</summary>
    public bool TryWriteProcess(string id, int turn, AgentProcessRecord process) => TryWriteOnce(path: FileOf(id: id, name: $"turn-{turn}.process.json"), value: process);
    /// <summary>Writes a turn's end record unless one is already written.</summary>
    /// <returns>Whether this call wrote it.</returns>
    public bool TryWriteEnd(string id, int turn, AgentEndRecord end) => TryWriteOnce(path: FileOf(id: id, name: $"turn-{turn}.end.json"), value: end);
    /// <summary>Reads a turn's event stream so far: complete lines only, so an event being written is not read half.</summary>
    public IReadOnlyList<string> Events(string id, int turn) {
        var path = EventsOf(id: id, turn: turn);

        if (!File.Exists(path: path)) { return []; }
        using var stream = new FileStream(options: FileOptions.SequentialScan, access: FileAccess.Read, bufferSize: 65536, mode: FileMode.Open, path: path, share: (FileShare.ReadWrite | FileShare.Delete));
        using var reader = new StreamReader(stream: stream);
        var text = reader.ReadToEnd();
        var end = text.LastIndexOf(value: '\n');

        return ((end < 0) ? [] : text[..end].Split(separator: '\n').Select(selector: static line => line.TrimEnd(trimChar: '\r')).ToArray());
    }

    private static T? Read<T>(string path) where T : class {
        try {
            if (!File.Exists(path: path)) { return null; }
            // A reader may still hold the previous relay record when a retry archives it.
            using var stream = new FileStream(path: path, mode: FileMode.Open, access: FileAccess.Read, share: (FileShare.Read | FileShare.Delete));

            return JsonSerializer.Deserialize<T>(utf8Json: stream, options: Json);
        } catch (Exception exception) when (exception is JsonException or IOException) {
            return null;
        }
    }
    private static bool TryWriteOnce<T>(string path, T value) {
        if (File.Exists(path: path)) { return false; }
        using var pending = AtomicFile.StageAllText(contents: JsonSerializer.Serialize(options: Json, value: value), path: path);

        try {
            pending.Commit(overwrite: false);
            return true;
        } catch (IOException) when (File.Exists(path: path)) {
            return false;
        }
    }
}
