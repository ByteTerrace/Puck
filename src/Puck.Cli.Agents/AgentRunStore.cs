using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using Puck.Abstractions;
using Puck.Confinement;

namespace Puck.Cli.Agents;

/// <summary>
/// The store of agent runs every worktree of a repository shares: one directory per run under the main checkout's
/// <c>.claude/agents</c>, beside the shared leases, so any agent in any worktree, and any later session, finds a run by
/// its id. Each record has one writer and is published whole: the run and the turn's claim by its launcher, the
/// supervisor record by the launch that started it, the process record and the turn summary by the supervisor, and the end
/// record by whichever of the supervisor, <c>stop</c> and a failed launch comes first. A held relay can be replaced,
/// keeping the previous request and hold under numbered names.
/// </summary>
/// <param name="root">The store's directory.</param>
public sealed class AgentRunStore(string root) {
    /// <summary>The store's directory under the main checkout.</summary>
    public static readonly string DirectoryUnderCheckout = Path.Combine(path1: ".claude", path2: "agents");
    private const string RunFile = "run.json";
    private const string RelayFile = "relay.json";
    private const string HoldFile = "relay.held.json";

    /// <summary>Gets the store's directory.</summary>
    public string Root { get; } = root;
    /// <summary>Gets the directory holding the supervisors' private CLI copies, one per build.</summary>
    public string Builds => Path.Combine(path1: Root, path2: ".cli");

    // Lifecycle changes can proceed together. Only pruning needs exclusive access, from discovery through removal.
    private string PruneLock => Path.Combine(path1: Root, path2: ".prune.lock");

    internal FileStream? TryBeginPrune() => FileLock.TryAcquire(path: PruneLock);
    internal Task<FileStream?> HoldRelayAsync(string id, CancellationToken cancellationToken) =>
        FileLock.AcquireAsync(cancellationToken: cancellationToken, path: FileOf(id: id, name: "relay.lock"));
    internal Task<FileStream?> HoldAsync(CancellationToken cancellationToken) => FileLockWait.AcquireAsync(
        cancellationToken: cancellationToken,
        open: () => FileLock.TryAcquireShared(path: PruneLock)
    );

    /// <summary>Opens the store of the repository <paramref name="checkout"/> is a worktree of.</summary>
    /// <param name="checkout">Any directory in any worktree of the repository.</param>
    /// <returns>The store, or <see langword="null"/> when <paramref name="checkout"/> is in no git repository.</returns>
    public static AgentRunStore? Of(string checkout) => (CliGit.TryResolveMainCheckout(mainCheckout: out var main, repository: checkout)
        ? new AgentRunStore(root: Path.GetFullPath(path: Path.Combine(path1: main, path2: DirectoryUnderCheckout)))
        : null);
    /// <summary>Whether <paramref name="id"/> can name a run: letters, digits, '-', '_' and '.', starting with a letter or
    /// digit, at most 80 characters.</summary>
    public static bool IsValidId(string id) => ((id.Length is > 0 and <= 80) && char.IsAsciiLetterOrDigit(c: id[0]) &&
        id.All(predicate: static c => (char.IsAsciiLetterOrDigit(c: c) || c is '-' or '_' or '.')));

    /// <summary>The directory of the run <paramref name="id"/>.</summary>
    public string RunDirectory(string id) => (IsValidId(id: id)
        ? Path.Combine(path1: Root, path2: id)
        : throw new ArgumentException(message: AgentRefusals.InvalidId(id: id), paramName: nameof(id)));
    /// <summary>The path of one of a run's files.</summary>
    public string FileOf(string id, string name) => Path.Combine(path1: RunDirectory(id: id), path2: name);
    /// <summary>The prompt file of a turn.</summary>
    public string PromptOf(string id, int turn) => TurnFile(id: id, turn: turn, suffix: "prompt.md");
    /// <summary>The event stream of a turn: the CLI's standard output, one event a line.</summary>
    public string EventsOf(string id, int turn) => TurnFile(id: id, turn: turn, suffix: "events.jsonl");
    /// <summary>The CLI's standard error for a turn.</summary>
    public string ErrorsOf(string id, int turn) => TurnFile(id: id, turn: turn, suffix: "stderr.log");
    /// <summary>The supervisor's own log for a turn.</summary>
    public string SupervisorLogOf(string id, int turn) => TurnFile(id: id, turn: turn, suffix: "supervisor.log");

    // The supervisor holds its log open for writing for its entire lifetime. Windows enforces write sharing
    // even across a process sandbox. Allow other readers so inspecting a log cannot keep a dead turn alive.
    internal bool HasSupervisorWriter(string id, int turn) {
        if (!OperatingSystem.IsWindows()) { return false; }
        var path = SupervisorLogOf(id: id, turn: turn);

        if (!File.Exists(path: path)) { return false; }
        try {
            using var log = File.OpenHandle(path: path, mode: FileMode.Open, access: FileAccess.Read, share: (FileShare.Read | FileShare.Delete));

            return false;
        } catch (IOException exception) when (FileLock.IsContention(exception: exception)) {
            return true;
        } catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) {
            return false;
        }
    }

    /// <summary>Every run in the store, oldest first: the run directories that hold a run record, the supervisors' CLI copies
    /// and a directory a failed create left behind excluded.</summary>
    public IReadOnlyList<AgentRunRecord> Runs() {
        if (!Directory.Exists(path: Root)) { return []; }
        return [.. new DirectoryInfo(path: Root).EnumerateDirectories()
            .Select(selector: directory => (IsValidId(id: directory.Name) ? Run(id: directory.Name) : null))
            .OfType<AgentRunRecord>()
            .OrderBy(keySelector: static run => run.CreatedUtc)
            .ThenBy(keySelector: static run => run.Id, comparer: StringComparer.Ordinal)];
    }
    /// <summary>Creates a run's directory and writes its record, refusing an id already taken.</summary>
    /// <param name="run">The run.</param>
    /// <returns>Whether it was created; <see langword="false"/> when the id is taken.</returns>
    public bool TryCreate(AgentRunRecord run) {
        if (Directory.Exists(path: RunDirectory(id: run.Id))) { return false; }
        Directory.CreateDirectory(path: RunDirectory(id: run.Id));
        return TryWriteOnce(path: FileOf(id: run.Id, name: RunFile), type: AgentStoreContext.Default.AgentRunRecord, value: run);
    }
    /// <summary>Reads a run's record.</summary>
    public AgentRunRecord? Run(string id) {
        if (!IsValidId(id: id)) { return null; }
        var run = Read(path: FileOf(id: id, name: RunFile), type: AgentStoreContext.Default.AgentRunRecord);

        // A record copied to the wrong directory must never direct an operation at a different run.
        return (((run is not null) && PuckPaths.Comparer.Equals(x: run.Id, y: id)) ? run : null);
    }
    /// <summary>Removes a run's directory and everything in it.</summary>
    internal void Remove(string id) => ConfinedDirectory.RemoveTree(path: RunDirectory(id: id));

    /// <summary>The highest turn claimed so far, or 0. Turns are counted in order, so a stray later claim past a gap is no
    /// turn.</summary>
    public int LastTurn(string id) {
        var turn = 0;

        while (File.Exists(path: TurnFile(id: id, turn: (turn + 1), suffix: "json"))) { turn++; }
        return turn;
    }
    /// <summary>Claims a turn, the first thing its launcher writes: only one launcher of a turn succeeds.</summary>
    public bool TryClaimTurn(string id, AgentTurnRecord turn) => TryWriteOnce(path: TurnFile(id: id, turn: turn.Turn, suffix: "json"), type: AgentStoreContext.Default.AgentTurnRecord, value: turn);
    /// <summary>Reads a turn's claim.</summary>
    public AgentTurnRecord? Turn(string id, int turn) => Read(path: TurnFile(id: id, turn: turn, suffix: "json"), type: AgentStoreContext.Default.AgentTurnRecord);
    /// <summary>Writes a claimed turn's prompt once.</summary>
    public bool TryWritePrompt(string id, int turn, string prompt) {
        var path = PromptOf(id: id, turn: turn);

        if (File.Exists(path: path)) { return false; }
        using var pending = AtomicFile.StageAllText(contents: prompt, path: path);

        return Publish(pending: pending, path: path);
    }
    /// <summary>Reads a turn's supervisor record.</summary>
    public AgentSupervisorRecord? Supervisor(string id, int turn) => Read(path: TurnFile(id: id, turn: turn, suffix: "supervisor.json"), type: AgentStoreContext.Default.AgentSupervisorRecord);
    /// <summary>Writes a turn's supervisor record once.</summary>
    public bool TryWriteSupervisor(string id, int turn, AgentSupervisorRecord supervisor) => TryWriteOnce(
        path: TurnFile(id: id, turn: turn, suffix: "supervisor.json"),
        type: AgentStoreContext.Default.AgentSupervisorRecord,
        value: supervisor
    );
    /// <summary>Reads a turn's process record.</summary>
    public AgentProcessRecord? Process(string id, int turn) => Read(path: TurnFile(id: id, turn: turn, suffix: "process.json"), type: AgentStoreContext.Default.AgentProcessRecord);
    /// <summary>Writes a turn's process record once.</summary>
    public bool TryWriteProcess(string id, int turn, AgentProcessRecord process) => TryWriteOnce(
        path: TurnFile(id: id, turn: turn, suffix: "process.json"),
        type: AgentStoreContext.Default.AgentProcessRecord,
        value: process
    );
    /// <summary>Reads a turn's end record.</summary>
    public AgentEndRecord? End(string id, int turn) => Read(path: TurnFile(id: id, turn: turn, suffix: "end.json"), type: AgentStoreContext.Default.AgentEndRecord);
    /// <summary>Writes a turn's end record unless one is already written.</summary>
    /// <returns>Whether this call wrote it.</returns>
    public bool TryWriteEnd(string id, int turn, AgentEndRecord end) => TryWriteOnce(
        path: TurnFile(id: id, turn: turn, suffix: "end.json"),
        type: AgentStoreContext.Default.AgentEndRecord,
        value: end
    );
    /// <summary>Reads what a turn's supervisor last published about it.</summary>
    public AgentTurnSummary? Summary(string id, int turn) =>
        (Read(path: TurnFile(id: id, turn: turn, suffix: "summary.json"), type: AgentStoreContext.Default.AgentTurnSummary) is { Through: >= 0 } summary) ? summary : null;
    /// <summary>Publishes what a turn's supervisor knows of it, replacing what it published before; only the supervisor
    /// writes it.</summary>
    /// <exception cref="IOException">The summary could not be published; the previous one stands.</exception>
    /// <exception cref="UnauthorizedAccessException">The summary could not be published; the previous one stands.</exception>
    public void WriteSummary(string id, int turn, AgentTurnSummary summary) => AtomicFile.WriteVerifiedCache(
        path: TurnFile(id: id, turn: turn, suffix: "summary.json"),
        state: summary,
        write: static (stream, value) => JsonSerializer.Serialize(jsonTypeInfo: AgentStoreContext.Default.AgentTurnSummary, utf8Json: stream, value: value)
    );

    /// <summary>Reads what a run's commit range changed, as last recorded.</summary>
    public AgentChangeRecord? Change(string id) => Read(path: FileOf(id: id, name: "change.json"), type: AgentStoreContext.Default.AgentChangeRecord);
    /// <summary>Records what a run's commit range changed. Any reader may: the same range always records the same change.</summary>
    /// <exception cref="IOException">The record could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The record could not be written.</exception>
    internal void WriteChange(string id, AgentChangeRecord change) {
        // A report can finish its Git queries after pruning. Never recreate the directory to write a cache.
        using var hold = FileLock.TryAcquireShared(path: PruneLock);

        if ((hold is null) || !File.Exists(path: FileOf(id: id, name: RunFile))) { return; }
        AtomicFile.WriteVerifiedCache(
            path: FileOf(id: id, name: "change.json"),
            state: change,
            write: static (stream, value) => JsonSerializer.Serialize(jsonTypeInfo: AgentStoreContext.Default.AgentChangeRecord, utf8Json: stream, value: value)
        );
    }

    /// <summary>Reads the relay asked of a run, or <see langword="null"/> when none was.</summary>
    public AgentRelayRecord? Relay(string id) => Read(path: FileOf(id: id, name: RelayFile), type: AgentStoreContext.Default.AgentRelayRecord);
    /// <summary>Reads why a run's relay was held, or <see langword="null"/> when it was not.</summary>
    public AgentRelayHold? RelayHold(string id) => Read(path: FileOf(id: id, name: HoldFile), type: AgentStoreContext.Default.AgentRelayHold);
    /// <summary>Records once why a run's relay was held.</summary>
    public bool TryWriteRelayHold(string id, AgentRelayHold hold) => TryWriteOnce(path: FileOf(id: id, name: HoldFile), type: AgentStoreContext.Default.AgentRelayHold, value: hold);
    /// <summary>Writes the relay asked of a run, once. A retry may replace only the hold it observed: the earlier request
    /// and its hold are kept as <c>relay.&lt;n&gt;.json</c> and <c>relay.&lt;n&gt;.held.json</c>.</summary>
    /// <param name="id">The run.</param>
    /// <param name="relay">The request.</param>
    /// <param name="replace">The hold the caller saw, which this request replaces; <see langword="null"/> for a first request.</param>
    /// <returns>Whether this call wrote it.</returns>
    public bool TryWriteRelay(string id, AgentRelayRecord relay, AgentRelayHold? replace = null) {
        var path = FileOf(id: id, name: RelayFile);

        if (replace is null) { return TryWriteOnce(path: path, type: AgentStoreContext.Default.AgentRelayRecord, value: relay); }
        // Retries are serialized across processes, and relay.json stays present throughout, so a fresh request cannot
        // claim the run between archiving the old request and publishing its replacement.
        var gate = FileLock.TryAcquire(path: FileOf(id: id, name: "relay.lock"));

        if (gate is null) { return false; }
        using (gate) {
            if (RelayHold(id: id) != replace) { return false; }
            using var pending = AtomicFile.StageAllBytes(bytes: JsonSerializer.SerializeToUtf8Bytes(jsonTypeInfo: AgentStoreContext.Default.AgentRelayRecord, value: relay), path: path);
            var archive = 1;

            while (File.Exists(path: FileOf(id: id, name: $"relay.{archive}.json"))) { archive++; }
            File.Copy(destFileName: FileOf(id: id, name: $"relay.{archive}.json"), sourceFileName: path);
            pending.Commit();
            File.Move(destFileName: FileOf(id: id, name: $"relay.{archive}.held.json"), sourceFileName: FileOf(id: id, name: HoldFile));
            return true;
        }
    }

    private string TurnFile(string id, int turn, string suffix) => FileOf(id: id, name: string.Create(provider: CultureInfo.InvariantCulture, handler: $"turn-{turn}.{suffix}"));
    // A record that is missing, not whole JSON, or not the record's shape reads as absent rather than failing whoever reads
    // the run: a reader that finds a record torn by a crash sees the run as if that writer never wrote.
    private static T? Read<T>(string path, JsonTypeInfo<T> type) where T : class {
        if (!File.Exists(path: path)) { return null; }
        try {
            return JsonSerializer.Deserialize(jsonTypeInfo: type, utf8Json: AtomicFile.ReadAllBytes(path: path));
        } catch (Exception exception) when (exception is JsonException or IOException) {
            return null;
        }
    }
    private static bool TryWriteOnce<T>(string path, JsonTypeInfo<T> type, T value) {
        if (File.Exists(path: path)) { return false; }
        using var pending = AtomicFile.StageAllBytes(bytes: JsonSerializer.SerializeToUtf8Bytes(jsonTypeInfo: type, value: value), path: path);

        return Publish(pending: pending, path: path);
    }
    // The first writer of a record keeps it.
    private static bool Publish(AtomicFile.PendingWrite pending, string path) {
        try {
            pending.Commit(overwrite: false);
            return true;
        } catch (IOException) when (File.Exists(path: path)) {
            return false;
        }
    }
}
