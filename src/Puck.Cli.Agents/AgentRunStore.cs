using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using Puck.Abstractions;
using Puck.Confinement;
using Puck.Hosting;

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

    /// <summary>
    /// The run store format this CLI writes and reads: format 1 kept supervisor identity in <c>turn-&lt;n&gt;.json</c> and
    /// <c>turn-&lt;n&gt;.heartbeat</c>; format 2 moves them to <c>turn-&lt;n&gt;.supervisor.json</c> and
    /// <c>turn-&lt;n&gt;.summary.json</c>. Raise this whenever a layout or liveness meaning changes incompatibly.
    /// </summary>
    public const int Format = 2;

    private const string FormatFile = "format";
    private const string HoldFile = "relay.held.json";
    private const string RelayFile = "relay.json";
    private const string RunFile = "run.json";
    // Older change.json figures include imported commits and lines.
    private const string ChangeFile = "own-change.json";

    /// <summary>Gets the store's directory.</summary>
    public string Root { get; } = root;

    // A waiter must distinguish an absent record (no relay, no end) from a failed read.
    private bool Strict { get; init; }

    internal AgentRunStore ForWait() => new(root: Root) { Strict = true };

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
        id.All(predicate: static c => (char.IsAsciiLetterOrDigit(c: c) || (c is '-' or '_' or '.'))));
    /// <summary>The directory of the run <paramref name="id"/>.</summary>
    public string RunDirectory(string id) => (IsValidId(id: id)
        ? Path.Combine(path1: Root, path2: id)
        : throw new ArgumentException(message: AgentRefusals.InvalidId(id: id), paramName: nameof(id)));
    /// <summary>The path of one of a run's files.</summary>
    public string FileOf(string id, string name) => Path.Combine(path1: RunDirectory(id: id), path2: name);
    /// <summary>The prompt file of a turn.</summary>
    public string PromptOf(string id, int turn) => TurnFile(id: id, suffix: "prompt.md", turn: turn);
    /// <summary>The event stream of a turn: the CLI's standard output, one event a line.</summary>
    public string EventsOf(string id, int turn) => TurnFile(id: id, suffix: "events.jsonl", turn: turn);
    /// <summary>The CLI's standard error for a turn.</summary>
    public string ErrorsOf(string id, int turn) => TurnFile(id: id, suffix: "stderr.log", turn: turn);
    /// <summary>The supervisor's own log for a turn.</summary>
    public string SupervisorLogOf(string id, int turn) => TurnFile(id: id, suffix: "supervisor.log", turn: turn);
    /// <summary>The legacy format-1 heartbeat file of a turn.</summary>
    public string HeartbeatOf(string id, int turn) => TurnFile(id: id, suffix: "heartbeat", turn: turn);
    /// <summary>Identifies the running CLI build as a store writer.</summary>
    /// <param name="checkout">The checkout directory the writer runs in, or <see langword="null"/> to discover it from
    /// the working directory.</param>
    public static AgentStoreWriter CurrentWriter(string? checkout = null) {
        var stamp = BuildStamp.Running;
        var revision = (stamp.Known ? $"{stamp.Revision}{(stamp.Dirty ? $" dirty:{stamp.Tree}" : string.Empty)}" : null);
        var resolvedCheckout = (checkout ?? Puck.SourceTreeStamp.CheckoutAbove(start: Environment.CurrentDirectory));
        var normalizedCheckout = ((resolvedCheckout is not null)
            ? PuckPaths.Slashed(path: Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: resolvedCheckout)))
            : null);
        var build = (CliRevision.LeaseSpeaker?.Directory ?? (CliRevision.ResolvedKey ?? CliRevision.Built));

        return new AgentStoreWriter(Build: build, Checkout: normalizedCheckout, Revision: revision);
    }
    /// <summary>Reads the highest format version and writer recorded at the store root, or <see langword="null"/> when none
    /// is recorded.</summary>
    public AgentStoreFormatRecord? StoreFormat() {
        var path = Path.Combine(path1: Root, path2: FormatFile);

        if (!File.Exists(path: path)) { return null; }
        try {
            using var document = JsonDocument.Parse(utf8Json: AtomicFile.ReadAllBytes(path: path));

            if ((document.RootElement.ValueKind != JsonValueKind.Object) ||
                !document.RootElement.TryGetProperty(propertyName: "format", value: out var formatProperty) ||
                (formatProperty.ValueKind != JsonValueKind.Number) ||
                !formatProperty.TryGetInt32(value: out var version)) {
                return null;
            }
            return new AgentStoreFormatRecord(
                Build: ReadString(element: document.RootElement, name: "build"),
                Checkout: ReadString(element: document.RootElement, name: "checkout"),
                Format: version,
                Revision: ReadString(element: document.RootElement, name: "revision")
            );
        } catch (Exception exception) when ((exception is JsonException or IOException or UnauthorizedAccessException)) {
            return null;
        }
    }

    /// <summary>Whether a directory exists for <paramref name="id"/>, whatever format its records use.</summary>
    internal bool Exists(string id) => (IsValidId(id: id) && Directory.Exists(path: RunDirectory(id: id)));
    // The supervisor holds its log open for writing for its entire lifetime. Windows enforces write sharing
    // even across a process sandbox. Allow other readers so inspecting a log cannot keep a dead turn alive.
    internal bool HasSupervisorWriter(string id, int turn) {
        if (!OperatingSystem.IsWindows()) { return false; }
        var path = SupervisorLogOf(id: id, turn: turn);

        if (!File.Exists(path: path)) { return false; }
        try {
            using var log = File.OpenHandle(path: path, mode: FileMode.Open, access: FileAccess.Read, share: FileShare.Read | FileShare.Delete);

            return false;
        } catch (IOException exception) when (FileLock.IsContention(exception: exception)) {
            return true;
        } catch (Exception exception) when ((exception is FileNotFoundException or DirectoryNotFoundException)) {
            return false;
        }
    }

    /// <summary>Every run in the store, oldest first. Directories without a valid run record are excluded.</summary>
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
        if (run.Format is null) { run = run with { Format = Format, Writer = (run.Writer ?? CurrentWriter()) }; }
        if (!TryWriteOnce(path: FileOf(id: run.Id, name: RunFile), type: AgentStoreContext.Default.AgentRunRecord, value: run)) { return false; }
        RecordStoreFormat(writer: (run.Writer ?? CurrentWriter()));
        return true;
    }
    /// <summary>Reads a run's record.</summary>
    public AgentRunRecord? Run(string id) {
        if (!IsValidId(id: id)) { return null; }
        var run = Read(path: FileOf(id: id, name: RunFile), runId: id, type: AgentStoreContext.Default.AgentRunRecord);

        if (run is null) {
            if (Directory.Exists(path: RunDirectory(id: id)) && (StoreFormat() is { Format: > Format } newer)) {
                throw new AgentStoreFormatException(
                    rawFormat: null,
                    recorded: newer.Format,
                    runId: id,
                    spoken: Format,
                    store: Root,
                    writer: newer.Writer
                );
            }
            return null;
        }
        // A record copied to the wrong directory must never direct an operation at a different run.
        if (PuckPaths.Comparer.Equals(x: run.Id, y: id)) { return run; }
        if (Strict) { throw new InvalidDataException(message: $"Expected run {id}, read {run.Id}."); }
        return null;
    }

    /// <summary>Removes a run's directory and everything in it.</summary>
    internal void Remove(string id) => ConfinedDirectory.RemoveTree(path: RunDirectory(id: id));

    /// <summary>The highest turn claimed so far, or 0. Turns are counted in order, so a stray later claim past a gap is no
    /// turn.</summary>
    public int LastTurn(string id) {
        var turn = 0;

        while (File.Exists(path: TurnFile(id: id, suffix: "json", turn: (turn + 1)))) { turn++; }
        return turn;
    }
    /// <summary>Claims a turn, the first thing its launcher writes: only one launcher of a turn succeeds.</summary>
    public bool TryClaimTurn(string id, AgentTurnRecord turn) {
        if (turn.Format is null) { turn = turn with { Format = Format, Writer = (turn.Writer ?? CurrentWriter()) }; }
        if (!TryWriteOnce(path: TurnFile(id: id, turn: turn.Turn, suffix: "json"), type: AgentStoreContext.Default.AgentTurnRecord, value: turn)) { return false; }
        RecordStoreFormat(writer: (turn.Writer ?? CurrentWriter()));
        return true;
    }
    /// <summary>Reads a turn's claim.</summary>
    public AgentTurnRecord? Turn(string id, int turn) => Read(path: TurnFile(id: id, suffix: "json", turn: turn), runId: id, type: AgentStoreContext.Default.AgentTurnRecord);
    /// <summary>Writes a claimed turn's prompt once.</summary>
    public bool TryWritePrompt(string id, int turn, string prompt) {
        var path = PromptOf(id: id, turn: turn);

        if (File.Exists(path: path)) { return false; }
        using var pending = AtomicFile.StageAllText(contents: prompt, path: path);

        return Publish(path: path, pending: pending);
    }
    /// <summary>Reads a turn's supervisor record, falling back to a legacy format-1 claim's inline supervisor.</summary>
    public AgentSupervisorRecord? Supervisor(string id, int turn) {
        if (Read(path: TurnFile(id: id, suffix: "supervisor.json", turn: turn), runId: id, type: AgentStoreContext.Default.AgentSupervisorRecord) is { } recorded) {
            return recorded;
        }
        if (Turn(id: id, turn: turn) is { Format: null or 1, SupervisorId: { } pid, SupervisorStartTicks: { } ticks } legacy) {
            return new AgentSupervisorRecord(Build: "legacy", Detached: (legacy.Detached ?? false), ProcessId: pid, StartTicks: ticks);
        }
        return null;
    }
    // A timeout and the first instruction of a slow supervisor race for this single decision.
    // A PID, an open log or an observation of a missing end cannot arbitrate that race.
    public bool TryOwnLaunch(string id, int turn, bool supervisor) => TryWriteOnce(
        path: TurnFile(id: id, suffix: "ownership.json", turn: turn), type: AgentStoreContext.Default.Boolean, value: supervisor
    );
    /// <summary>Writes a turn's supervisor record once.</summary>
    public bool TryWriteSupervisor(string id, int turn, AgentSupervisorRecord supervisor) => TryWriteOnce(
        path: TurnFile(id: id, suffix: "supervisor.json", turn: turn),
        type: AgentStoreContext.Default.AgentSupervisorRecord,
        value: supervisor
    );
    /// <summary>Reads a turn's process record.</summary>
    public AgentProcessRecord? Process(string id, int turn) => Read(path: TurnFile(id: id, suffix: "process.json", turn: turn), runId: id, type: AgentStoreContext.Default.AgentProcessRecord);
    /// <summary>Writes a turn's process record once.</summary>
    public bool TryWriteProcess(string id, int turn, AgentProcessRecord process) => TryWriteOnce(
        path: TurnFile(id: id, suffix: "process.json", turn: turn),
        type: AgentStoreContext.Default.AgentProcessRecord,
        value: process
    );
    /// <summary>Reads a turn's end record.</summary>
    public AgentEndRecord? End(string id, int turn) => Read(path: TurnFile(id: id, suffix: "end.json", turn: turn), runId: id, type: AgentStoreContext.Default.AgentEndRecord);
    /// <summary>Writes a turn's end record unless one is already written.</summary>
    /// <returns>Whether this call wrote it.</returns>
    public bool TryWriteEnd(string id, int turn, AgentEndRecord end) => TryWriteOnce(
        path: TurnFile(id: id, suffix: "end.json", turn: turn),
        type: AgentStoreContext.Default.AgentEndRecord,
        value: end
    );
    /// <summary>Reads what a turn's supervisor last published about it.</summary>
    public AgentTurnSummary? Summary(string id, int turn) =>
        ((Read(path: TurnFile(id: id, suffix: "summary.json", turn: turn), runId: id, type: AgentStoreContext.Default.AgentTurnSummary) is { Through: >= 0 } summary) ? summary : null);

    /// <summary>Whether a turn uses legacy format 1 (inline supervisor or heartbeat file without a summary).</summary>
    internal bool IsLegacyTurn(string id, int turn, AgentTurnRecord? launch) =>
        ((launch?.Format is null or 1) &&
        ((launch?.SupervisorId is not null) ||
         (!File.Exists(path: TurnFile(id: id, suffix: "summary.json", turn: turn)) && File.Exists(path: HeartbeatOf(id: id, turn: turn)))));
    /// <summary>When a legacy format-1 supervisor last wrote its heartbeat file, or <see langword="null"/> when absent.</summary>
    internal DateTimeOffset? LegacyHeartbeat(string id, int turn) {
        var path = HeartbeatOf(id: id, turn: turn);

        try {
            if (!File.Exists(path: path)) { return null; }
            var text = File.ReadAllText(path: path).Trim();

            if (DateTimeOffset.TryParse(input: text, formatProvider: CultureInfo.InvariantCulture, styles: DateTimeStyles.RoundtripKind, result: out var beat)) {
                return beat.ToUniversalTime();
            }
            return new DateTimeOffset(dateTime: File.GetLastWriteTimeUtc(path: path), offset: TimeSpan.Zero);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return null;
        }
    }
    /// <summary>When a legacy format-1 turn's event stream last received bytes, or <see langword="null"/> when empty or absent.</summary>
    internal DateTimeOffset? LegacyLastEventUtc(string id, int turn) {
        try {
            var info = new FileInfo(fileName: EventsOf(id: id, turn: turn));

            return ((info.Exists && (info.Length > 0)) ? new DateTimeOffset(dateTime: info.LastWriteTimeUtc, offset: TimeSpan.Zero) : null);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return null;
        }
    }
    /// <summary>When a turn's supervisor last showed it lives, from its summary or its legacy format-1 heartbeat.</summary>
    internal DateTimeOffset? BeatUtc(string id, int turn, AgentTurnSummary? summary, AgentTurnRecord? launch) =>
        (summary?.BeatUtc ?? (IsLegacyTurn(id: id, launch: launch, turn: turn) ? LegacyHeartbeat(id: id, turn: turn) : null));

    /// <summary>Publishes what a turn's supervisor knows of it, replacing what it published before; only the supervisor
    /// writes it.</summary>
    /// <exception cref="IOException">The summary could not be published; the previous one stands.</exception>
    /// <exception cref="UnauthorizedAccessException">The summary could not be published; the previous one stands.</exception>
    public void WriteSummary(string id, int turn, AgentTurnSummary summary) => AtomicFile.WriteVerifiedCache(
        path: TurnFile(id: id, suffix: "summary.json", turn: turn),
        state: summary,
        write: static (stream, value) => JsonSerializer.Serialize(jsonTypeInfo: AgentStoreContext.Default.AgentTurnSummary, utf8Json: stream, value: value)
    );
    /// <summary>Reads what a run's commit range changed, as last recorded.</summary>
    public AgentChangeRecord? Change(string id) => Read(path: FileOf(id: id, name: ChangeFile), runId: id, type: AgentStoreContext.Default.AgentChangeRecord);

    /// <summary>Records what a run's commit range changed. Any reader may: the same range always records the same change.</summary>
    /// <exception cref="IOException">The record could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The record could not be written.</exception>
    internal void WriteChange(string id, AgentChangeRecord change) {
        // A report can finish its Git queries after pruning. Never recreate the directory to write a cache.
        using var hold = FileLock.TryAcquireShared(path: PruneLock);

        if ((hold is null) || !File.Exists(path: FileOf(id: id, name: RunFile))) { return; }
        AtomicFile.WriteVerifiedCache(
            path: FileOf(id: id, name: ChangeFile),
            state: change,
            write: static (stream, value) => JsonSerializer.Serialize(jsonTypeInfo: AgentStoreContext.Default.AgentChangeRecord, utf8Json: stream, value: value)
        );
    }

    /// <summary>Reads the relay asked of a run, or <see langword="null"/> when none was.</summary>
    public AgentRelayRecord? Relay(string id) => Read(path: FileOf(id: id, name: RelayFile), runId: id, type: AgentStoreContext.Default.AgentRelayRecord);
    /// <summary>Reads why a run's relay was held, or <see langword="null"/> when it was not.</summary>
    public AgentRelayHold? RelayHold(string id) => Read(path: FileOf(id: id, name: HoldFile), runId: id, type: AgentStoreContext.Default.AgentRelayHold);
    /// <summary>Records once why a run's relay was held.</summary>
    public bool TryWriteRelayHold(string id, AgentRelayHold hold) => TryWriteOnce(path: FileOf(id: id, name: HoldFile), type: AgentStoreContext.Default.AgentRelayHold, value: hold);
    /// <summary>Records the first relay asked of a run, once.</summary>
    public bool TryWriteRelay(string id, AgentRelayRecord relay) =>
        TryWriteOnce(path: FileOf(id: id, name: RelayFile), type: AgentStoreContext.Default.AgentRelayRecord, value: relay);

    // Only the holder of the chain can retry. Keep relay.json present throughout and archive the old pair.
    internal void ReplaceHeldRelay(string id, AgentRelayRecord relay) {
        var path = FileOf(id: id, name: RelayFile);
        using var pending = AtomicFile.StageAllBytes(bytes: JsonSerializer.SerializeToUtf8Bytes(jsonTypeInfo: AgentStoreContext.Default.AgentRelayRecord, value: relay), path: path);
        var archive = 1;

        while (File.Exists(path: FileOf(id: id, name: $"relay.{archive}.json"))) { archive++; }
        File.Copy(destFileName: FileOf(id: id, name: $"relay.{archive}.json"), sourceFileName: path);
        pending.Commit();
        File.Move(destFileName: FileOf(id: id, name: $"relay.{archive}.held.json"), sourceFileName: FileOf(id: id, name: HoldFile));
    }

    private void RecordStoreFormat(AgentStoreWriter writer) {
        try {
            var existing = StoreFormat();

            if (existing is { Format: > Format }) { return; }
            if ((existing is { Format: Format }) &&
                ((existing.Revision is not null) || (writer.Revision is null)) &&
                ((existing.Checkout is not null) || (writer.Checkout is null))) {
                return;
            }
            AtomicFile.WriteVerifiedCache(
                path: Path.Combine(path1: Root, path2: FormatFile),
                state: new AgentStoreFormatRecord(Build: writer.Build, Checkout: writer.Checkout, Format: Format, Revision: writer.Revision),
                write: static (stream, value) => JsonSerializer.Serialize(jsonTypeInfo: AgentStoreContext.Default.AgentStoreFormatRecord, utf8Json: stream, value: value)
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            // A racing writer or a read-only store root must not fail a run creation whose record is already published.
        }
    }
    private string TurnFile(string id, int turn, string suffix) => FileOf(id: id, name: string.Create(provider: CultureInfo.InvariantCulture, handler: $"turn-{turn}.{suffix}"));
    // A record that is missing, not whole JSON, or not the record's shape reads as absent rather than failing whoever reads
    // the run: a reader that finds a record torn by a crash sees the run as if that writer never wrote. A record or store
    // stamped with an unsupported format always refuses so liveness and quiet time are never misread.
    private T? Read<T>(string path, JsonTypeInfo<T> type, string? runId) where T : class {
        if (!Strict && !File.Exists(path: path)) { return null; }
        try {
            var bytes = AtomicFile.ReadAllBytes(path: path);

            EnsureSupportedFormat(bytes: bytes, runId: runId);
            return (JsonSerializer.Deserialize(jsonTypeInfo: type, utf8Json: bytes) ?? throw new JsonException(message: $"Empty record: {path}."));
        } catch (Exception exception) when ((exception is FileNotFoundException or DirectoryNotFoundException)) {
            return null;
        } catch (JsonException) {
            if (StoreFormat() is { Format: > Format } newer) {
                throw new AgentStoreFormatException(
                    rawFormat: null,
                    recorded: newer.Format,
                    runId: runId,
                    spoken: Format,
                    store: Root,
                    writer: newer.Writer
                );
            }
            if (Strict) { throw; }
            return null;
        } catch (IOException) when (!Strict) {
            return null;
        }
    }
    private void EnsureSupportedFormat(byte[] bytes, string? runId) {
        if (bytes.AsSpan().IndexOf(value: "\"format\""u8) < 0) { return; }
        JsonDocument document;

        try {
            document = JsonDocument.Parse(utf8Json: bytes);
        } catch (JsonException) {
            return;
        }
        using (document) {
            if ((document.RootElement.ValueKind != JsonValueKind.Object) ||
                !document.RootElement.TryGetProperty(propertyName: "format", value: out var formatProperty) ||
                (formatProperty.ValueKind == JsonValueKind.Null)) {
                return;
            }
            var version = 0;
            var valid = ((formatProperty.ValueKind == JsonValueKind.Number) && formatProperty.TryGetInt32(value: out version));

            if (valid && (version is >= 1 and <= Format)) { return; }
            var writer = (ReadWriter(root: document.RootElement) ?? StoreFormat()?.Writer);

            throw new AgentStoreFormatException(
                rawFormat: formatProperty.GetRawText(),
                recorded: (valid ? version : null),
                runId: runId,
                spoken: Format,
                store: Root,
                writer: writer
            );
        }
    }
    private static AgentStoreWriter? ReadWriter(JsonElement root) {
        if (root.TryGetProperty(propertyName: "writer", value: out var nested) && (nested.ValueKind == JsonValueKind.Object)) {
            return ReadWriterFields(element: nested);
        }
        return ReadWriterFields(element: root);
    }
    private static AgentStoreWriter? ReadWriterFields(JsonElement element) {
        var revision = ReadString(element: element, name: "revision");
        var checkout = ReadString(element: element, name: "checkout");
        var build = ReadString(element: element, name: "build");

        return (((revision is not null) || (checkout is not null) || (build is not null))
            ? new AgentStoreWriter(Build: build, Checkout: checkout, Revision: revision)
            : null);
    }
    private static string? ReadString(JsonElement element, string name) =>
        ((element.TryGetProperty(propertyName: name, value: out var property) && (property.ValueKind == JsonValueKind.String))
            ? property.GetString()
            : null);
    private static bool TryWriteOnce<T>(string path, JsonTypeInfo<T> type, T value) {
        if (File.Exists(path: path)) { return false; }
        using var pending = AtomicFile.StageAllBytes(bytes: JsonSerializer.SerializeToUtf8Bytes(jsonTypeInfo: type, value: value), path: path);

        return Publish(path: path, pending: pending);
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
