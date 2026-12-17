using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using ModelContextProtocol.Protocol;

using Puck.Confinement;
using Puck.Hosting;

namespace Puck.Mcp;

/// <summary>One unit of work the Operator adapter dispatched: a World start, console script, capture or relay wait. Its id is
/// the answer's <c>operationId</c>; the work runs on its own, never bounded by any call that waits for it, and its outcome
/// stays answerable by id after the call that dispatched it has returned, from a later call or another session.</summary>
internal sealed class OperatorOperation {
    internal OperatorOperation(string id, string kind, string summary, long begun, CancellationTokenSource stop) {
        Begun = begun;
        Id = id;
        Kind = kind;
        Stop = stop;
        Summary = summary;
    }

    /// <summary>Gets the operation's id, which every answer about it carries as <c>operationId</c>.</summary>
    public string Id { get; }
    /// <summary>Gets what the operation is: <c>start</c>, <c>exec</c>, <c>capture</c> or <c>relay</c>.</summary>
    public string Kind { get; }
    /// <summary>Gets what the operation does, in one line: its script's first line, or the document it starts.</summary>
    public string Summary { get; }
    /// <summary>Gets when the operation was admitted, on the registry's clock.</summary>
    public long Begun { get; }
    /// <summary>Gets the source that cancels the operation: an explicit cancel, or the session's end.</summary>
    public CancellationTokenSource Stop { get; }
    /// <summary>Gets or sets where the operation is while it runs, such as <c>building</c>, <c>queued behind …</c> or
    /// <c>running</c>.</summary>
    public volatile string Stage = "running";
    /// <summary>Gets or sets a further line a pending answer carries, such as a booting World's last standard-error
    /// line, or <see langword="null"/>.</summary>
    public Func<string?>? Detail;
    /// <summary>Gets or sets the World the operation reached once it is known, as an unnamed call's answer names it.</summary>
    public OperatorMcpWorldRef? World;
    /// <summary>Gets the operation's work, which completes with its answer and never faults.</summary>
    public Task<CallToolResult> Work { get; internal set; } = Task.FromResult(result: new CallToolResult());
}

/// <summary>
/// The operations this adapter dispatched, by id. A call admits its work here and waits for it as long as its own
/// window allows; when the window passes first the call answers <c>pending</c> with the id and the work continues, its
/// attachment and ordering intact, so a later <c>puck_wait</c> answers the moment it ends. Every operation is recorded in
/// a file of its own (<c>puck-mcp-operations/&lt;id&gt;.json</c> beside the Worlds' attachment files) when it is
/// admitted and again when it ends, so its outcome is answerable after this session ends, and a session that holds no
/// operation by an id reads, or waits on, that record. Disposal cancels every operation still running, and their
/// records say so.
/// </summary>
internal sealed class OperatorOperations : IDisposable {
    // Completed operations kept in memory for their answers, images included.
    private const int RetainedOperations = 256;
    // Records kept on disk across every session of the user, oldest pruned first.
    private const int RecordedOperations = 512;
    // The most recently ended operations puck_worlds lists beside the pending ones.
    private const int ListedEnded = 8;
    private static readonly TimeSpan AdapterCheck = TimeSpan.FromSeconds(seconds: 30);

    private readonly TimeProvider m_clock;
    private readonly string m_directory;
    private readonly ConcurrentDictionary<string, OperatorOperation> m_operations = new(comparer: StringComparer.Ordinal);
    private readonly CancellationTokenSource m_shutdown = new();
    private readonly Lock m_admission = new();
    private int m_disposed;
    private readonly DateTimeOffset m_sessionStarted = new(dateTime: System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime());

    /// <summary>Initializes a new instance of the <see cref="OperatorOperations"/> class.</summary>
    /// <param name="directory">The directory the operation records live in.</param>
    /// <param name="clock">The clock elapsed times and windows run on.</param>
    public OperatorOperations(string directory, TimeProvider clock) {
        m_clock = clock;
        m_directory = directory;
    }

    /// <summary>Gets the directory the operation records live in.</summary>
    public string Directory => m_directory;

    // A client can lose even the pending answer. Repeating the original leg id joins its
    // outstanding wait. After an end, a fresh request observes any continuation of the relay.
    internal OperatorOperation Follow(string id, Func<OperatorOperation, CancellationToken, Task<CallToolResult>> run) {
        lock (m_admission) {
            return Running.FirstOrDefault(predicate: entry => ((entry.Kind == "relay") && (entry.Summary == id)))
                ?? Admit(kind: "relay", summary: id, stage: $"following {id}", run: run);
        }
    }

    /// <summary>Admits an operation and starts its work at once. The work's cancellation token is the operation's own
    /// (an explicit cancel or the session's end), never a call's; its answer is stamped with the operation's id and
    /// recorded when it ends.</summary>
    /// <param name="kind">What the operation is.</param>
    /// <param name="summary">What it does, in one line.</param>
    /// <param name="run">The work; an exception it throws becomes a refusal naming it.</param>
    /// <param name="world">The World it reaches, when already known.</param>
    /// <param name="inline">Whether the work starts on the admitting thread and runs there until it first waits, so its
    /// stage (queued behind another, or running) is set before the admission answers; work that may run long before its
    /// first wait starts on the pool.</param>
    /// <param name="stage">Where the operation is when admitted, before its work says otherwise.</param>
    /// <returns>The admitted operation.</returns>
    public OperatorOperation Admit(string kind, string summary, Func<OperatorOperation, CancellationToken, Task<CallToolResult>> run, OperatorMcpWorldRef? world = null, bool inline = false, string stage = "running") {
        ObjectDisposedException.ThrowIf(condition: (Volatile.Read(location: ref m_disposed) != 0), instance: this);
        OperatorOperation operation;

        lock (m_admission) {
            foreach (var old in m_operations.Values.Where(predicate: static entry => entry.Work.IsCompleted).OrderBy(keySelector: static entry => entry.Begun)
                .Take(count: Math.Max(val1: 0, val2: ((m_operations.Count + 1) - RetainedOperations)))) {
                if (m_operations.TryRemove(key: old.Id, value: out var removed)) { removed.Stop.Dispose(); }
            }
            operation = new OperatorOperation(begun: m_clock.GetTimestamp(), id: Guid.NewGuid().ToString(format: "N"), kind: kind,
                stop: CancellationTokenSource.CreateLinkedTokenSource(token: m_shutdown.Token), summary: summary) { Stage = stage, World = world };
        }
        // The shell may share the record directory without seeing host processes. Hold the
        // marker from before publication until after the answer replaces the pending record.
        var active = MarkActive(id: operation.Id);
        if (active is not null) { Persist(operation: operation, result: null); }
        operation.Work = (inline ? ExecuteAsync() : Task.Run(function: ExecuteAsync));
        m_operations[operation.Id] = operation;
        Prune();
        return operation;

        async Task<CallToolResult> ExecuteAsync() {
            using var marker = active;
            CallToolResult result;

            try {
                result = await run(arg1: operation, arg2: operation.Stop.Token).ConfigureAwait(continueOnCapturedContext: false);
            } catch (OperationCanceledException) when (operation.Stop.IsCancellationRequested) {
                result = Ended(operation: operation, output: ((operation.Kind == "relay")
                    ? $"Wait cancelled. The relay is unaffected. Follow it again with puck_wait relay={operation.Summary}."
                    : m_shutdown.IsCancellationRequested
                    ? $"Operation {operation.Id} was cancelled when its session ended; work it had already dispatched may have applied, so inspect state before retrying."
                    : $"Operation {operation.Id} was cancelled; work it had already dispatched may have applied, so inspect state before retrying."));
            } catch (Exception error) {
                result = Ended(operation: operation, output: $"Operation {operation.Id} failed: {error.Message}");
            }
            result = Stamped(id: operation.Id, result: result);
            Persist(operation: operation, result: result);
            return result;
        }
    }
    /// <summary>Waits for an operation's answer as long as <paramref name="window"/> allows, answering <c>pending</c>
    /// with its id when the window passes first; the operation continues either way.</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="window">How long this call waits; zero answers at once.</param>
    /// <param name="cancellationToken">Ends this call's wait, never the operation.</param>
    /// <returns>The operation's answer, or its pending answer.</returns>
    public async Task<CallToolResult> AwaitAsync(OperatorOperation operation, TimeSpan window, CancellationToken cancellationToken) {
        try {
            return await operation.Work.WaitAsync(cancellationToken: cancellationToken, timeout: window, timeProvider: m_clock).ConfigureAwait(continueOnCapturedContext: false);
        } catch (TimeoutException) {
            return Pending(operation: operation);
        }
    }
    /// <summary>Waits for an operation by id: one this session holds, else the record another session (or an earlier
    /// one) left. A record change wakes the wait and a timer checks the adapter's liveness.</summary>
    /// <param name="id">The operation's id.</param>
    /// <param name="window">How long this call waits.</param>
    /// <param name="cancellationToken">Ends this call's wait.</param>
    /// <returns>The answer, a pending answer, or <see langword="null"/> when no operation or record has the id.</returns>
    public async Task<CallToolResult?> AwaitAsync(string id, TimeSpan window, CancellationToken cancellationToken) {
        if (m_operations.TryGetValue(key: id, value: out var held)) {
            return await AwaitAsync(cancellationToken: cancellationToken, operation: held, window: window).ConfigureAwait(continueOnCapturedContext: false);
        }
        var begun = m_clock.GetTimestamp();
        if ((id.Length != 32) || !id.All(predicate: char.IsAsciiHexDigitLower)) { return null; }
        using var signal = new DirectoryChangeSignal(filter: $"{id}.json");
        var seen = false;
        var transientErrors = 0;

        while (true) {
            var state = RecallState(id: id);

            if ((state.Kind == RecallKind.Missing) && !seen) { return null; }
            if (state.Kind != RecallKind.Found) {
                if (++transientErrors > 3) { return null; }
                var retryLeft = (window - m_clock.GetElapsedTime(startingTimestamp: begun));
                if (retryLeft <= TimeSpan.Zero) { return null; }
                var delay = TimeSpan.FromMilliseconds(milliseconds: 50);

                await Task.Delay(delay: ((retryLeft < delay) ? retryLeft : delay), timeProvider: m_clock, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                continue;
            }

            seen = true;
            transientErrors = 0;
            var recalled = state.Recalled!.Value;
            var left = (window - m_clock.GetElapsedTime(startingTimestamp: begun));
            if (!recalled.Pending || (left <= TimeSpan.Zero)) { return recalled.Answer; }
            signal.Watch(directories: [m_directory]);
            if (signal.TakeChanged()) { continue; }
            var check = (signal.Blind ? TimeSpan.FromSeconds(seconds: 1) : AdapterCheck);
            try {
                await signal.WhenChanged().WaitAsync(cancellationToken: cancellationToken, timeout: ((left < check) ? left : check), timeProvider: m_clock).ConfigureAwait(continueOnCapturedContext: false);
            } catch (TimeoutException) { }
            signal.TakeChanged();
        }
    }
    /// <summary>Gets an operation this session holds.</summary>
    /// <param name="id">The operation's id.</param>
    /// <param name="operation">The operation, when this method returns <see langword="true"/>.</param>
    /// <returns>Whether this session holds an operation with the id.</returns>
    public bool TryGet(string id, out OperatorOperation operation) => m_operations.TryGetValue(key: id, value: out operation!);
    /// <summary>The operations still pending, then the few most recently ended, as <c>puck_worlds</c> lists them.</summary>
    /// <returns>Each operation's id, kind, summary, status, stage and seconds since admission.</returns>
    internal OperatorMcpOperationEntry[] Listed() {
        var all = m_operations.Values.ToArray();

        return [
            .. all.Where(predicate: static operation => !operation.Work.IsCompleted).OrderBy(keySelector: static operation => operation.Begun).Select(selector: operation => Entry(operation: operation)),
            .. all.Where(predicate: static operation => operation.Work.IsCompleted).OrderByDescending(keySelector: static operation => operation.Begun).Take(count: ListedEnded).Select(selector: operation => Entry(operation: operation)),
        ];
    }
    /// <summary>The operations still pending, of every kind.</summary>
    internal IEnumerable<OperatorOperation> Running => m_operations.Values.Where(predicate: static operation => !operation.Work.IsCompleted);

    /// <summary>Cancels every operation still running and waits for each to end and record its end.</summary>
    public void Dispose() {
        if (Interlocked.Exchange(location1: ref m_disposed, value: 1) != 0) { return; }
        m_shutdown.Cancel();
        Abstractions.Waiting.HostWaits.SettleResult(reason: new Abstractions.Waiting.WaitReason(Subsystem: "mcp", WaitsFor: "an operator's cancelled operations"), source: "Puck.Mcp", task: Task.WhenAll(tasks: m_operations.Values.Select(selector: static operation => operation.Work)));
        foreach (var operation in m_operations.Values) { operation.Stop.Dispose(); }
        m_shutdown.Dispose();
    }

    /// <summary>The answer of an operation still running: its id, kind, stage, seconds since admission, the World it
    /// reached when known and its detail line.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The pending answer.</returns>
    internal CallToolResult Pending(OperatorOperation operation) {
        var elapsed = ((long)m_clock.GetElapsedTime(startingTimestamp: operation.Begun).TotalSeconds);
        var detail = operation.Detail?.Invoke();
        var data = new JsonObject {
            ["status"] = "pending",
            ["operationId"] = operation.Id,
            ["record"] = RecordPath(id: operation.Id),
            ["kind"] = operation.Kind,
            ["stage"] = operation.Stage,
            ["elapsedSeconds"] = elapsed,
        };

        if (detail is not null) { data["output"] = detail; }
        if (operation.World is { } world) { data["world"] = World(world: world); }
        return new CallToolResult {
            Content = [new TextContentBlock { Text = $"pending {operation.Id} {operation.Kind} {operation.Stage} {elapsed}s: puck_wait with operationId {operation.Id}, or puck mcp wait with the record path for an unbounded shell wait" }],
            IsError = false,
            StructuredContent = JsonElement.Parse(json: data.ToJsonString()),
        };
    }

    // A World as an answer names it: its process, and its attachment once it has one.
    private static JsonObject World(OperatorMcpWorldRef world) {
        var named = new JsonObject { ["processId"] = world.ProcessId };

        if (world.AttachmentId is { } attachment) { named["attachmentId"] = attachment; }
        return named;
    }
    // An operation the work could not answer itself, refused with a reason, in its kind's shape.
    private static CallToolResult Ended(OperatorOperation operation, string output) {
        var data = new JsonObject { ["status"] = ((operation.Kind is "start" or "relay") ? "refused" : "unknown"), ["output"] = output, ["isError"] = true };

        return new CallToolResult { Content = [new TextContentBlock { Text = output }], IsError = true, StructuredContent = JsonElement.Parse(json: data.ToJsonString()) };
    }
    // The answer with the operation's id in its structured content.
    private static CallToolResult Stamped(string id, CallToolResult result) {
        var data = ((result.StructuredContent is { } content) ? (JsonNode.Parse(json: content.GetRawText()) as JsonObject) : null) ?? new JsonObject();

        data["operationId"] = id;
        return new CallToolResult { Content = result.Content, IsError = result.IsError, Meta = result.Meta, StructuredContent = JsonElement.Parse(json: data.ToJsonString()) };
    }
    private OperatorMcpOperationEntry Entry(OperatorOperation operation) {
        var status = ((operation.Work is { IsCompletedSuccessfully: true } done) && (done.Result.StructuredContent is { } data) && data.TryGetProperty(propertyName: "status", value: out var said) && (said.ValueKind == JsonValueKind.String))
            ? said.GetString()!
            : "pending";

        return new OperatorMcpOperationEntry(
            ElapsedSeconds: ((int)m_clock.GetElapsedTime(startingTimestamp: operation.Begun).TotalSeconds),
            Kind: operation.Kind,
            OperationId: operation.Id,
            Stage: ((status == "pending") ? operation.Stage : null),
            Status: status,
            Summary: operation.Summary,
            World: operation.World
        );
    }

    // What a record says, read back: the answer it holds and whether the operation was still running when it was last
    // written by an adapter that still runs.
    private readonly record struct Recalled(CallToolResult Answer, bool Pending);
    private enum RecallKind { Found, Missing, TransientFailure }
    private readonly record struct RecallResult(RecallKind Kind, Recalled? Recalled = null);

    private string RecordPath(string id) => Path.Combine(path1: m_directory, path2: $"{id}.json");
    private string ImagePath(string id) => Path.Combine(path1: m_directory, path2: $"{id}.png");
    private string ActivePath(string id) => Path.Combine(path1: m_directory, path2: $"{id}.active");

    private IDisposable? MarkActive(string id) {
        try {
            _ = System.IO.Directory.CreateDirectory(path: m_directory);
            return File.OpenHandle(path: ActivePath(id: id), mode: FileMode.CreateNew, access: FileAccess.Write, share: FileShare.None, options: FileOptions.DeleteOnClose);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            AdapterLog.Write(line: $"[mcp.operations] could not mark {id} active: {error.Message}");
            return null;
        }
    }
    // An exclusive handle dies with its owner, even on a system where an unclean exit
    // can leave the file behind. Missing, delete-pending or readable means nobody holds it.
    private bool IsActive(string id) {
        try {
            using var marker = File.OpenHandle(path: ActivePath(id: id), share: (FileShare.ReadWrite | FileShare.Delete));
            return false;
        } catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) {
            return false;
        } catch (IOException error) when (Abstractions.FileLock.IsContention(exception: error)) {
            return true;
        }
    }

    // Writes the operation's record: on admission without an answer, and once more with the answer it ended with. A
    // record that cannot be written costs only the recall.
    private void Persist(OperatorOperation operation, CallToolResult? result) {
        try {
            _ = System.IO.Directory.CreateDirectory(path: m_directory);
            var record = new JsonObject {
                ["operationId"] = operation.Id,
                ["kind"] = operation.Kind,
                ["summary"] = operation.Summary,
                ["adapter"] = new JsonObject { ["processId"] = Environment.ProcessId, ["startedUtc"] = m_sessionStarted.ToString(format: "O", formatProvider: CultureInfo.InvariantCulture) },
                ["recordedUtc"] = m_clock.GetUtcNow().ToString(format: "O", formatProvider: CultureInfo.InvariantCulture),
            };

            if (operation.World is { } world) { record["world"] = World(world: world); }
            if (result is not null) {
                var image = result.Content.OfType<ImageContentBlock>().FirstOrDefault();

                if (image is not null) {
                    using var write = AtomicFile.StageAllBytes(path: ImagePath(id: operation.Id), bytes: image.DecodedData.Span);

                    write.Commit();
                }
                record["answer"] = new JsonObject {
                    ["text"] = string.Join(separator: "\n", values: result.Content.OfType<TextContentBlock>().Select(selector: static block => block.Text)),
                    ["isError"] = (result.IsError ?? false),
                    ["structuredContent"] = ((result.StructuredContent is { } data) ? JsonNode.Parse(json: data.GetRawText()) : null),
                    ["image"] = (image is not null),
                };
            }
            using var pending = AtomicFile.StageAllText(contents: record.ToJsonString(), path: RecordPath(id: operation.Id));

            pending.Commit();
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or InvalidDataException)) {
            AdapterLog.Write(line: $"[mcp.operations] could not record {operation.Id}: {error.Message}");
        }
    }
    // Reads a record this session does not hold: the answer it ended with, or, for one still running, a pending answer
    // while the adapter that runs it still runs and an unknown outcome once it does not. Distinguishes a missing record
    // from a transient read or parse failure so a wait can retry brief replacement contention.
    private RecallResult RecallState(string id) {
        JsonObject? record;
        bool active;

        try {
            // Probe first. Once the marker is gone the following read sees any published answer.
            active = IsActive(id: id);
            record = (JsonNode.Parse(utf8Json: AtomicFile.ReadAllBytes(path: RecordPath(id: id))) as JsonObject);
        } catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) {
            return new(Kind: RecallKind.Missing);
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or JsonException)) {
            return new(Kind: RecallKind.TransientFailure);
        }
        if (record is null) { return new(Kind: RecallKind.TransientFailure); }
        var kind = (record["kind"]?.GetValue<string>() ?? "exec");
        var adapter = record["adapter"]?["processId"]?.GetValue<int>() ?? 0;
        var worldProcess = record["world"]?["processId"]?.GetValue<int>();
        var note = $"Recorded by the adapter (process {adapter}) of an earlier or other session.";

        if (record["answer"] is JsonObject answer) {
            var data = (answer["structuredContent"]?.DeepClone() as JsonObject) ?? new JsonObject { ["status"] = "unknown" };
            var launched = data["processId"]?.GetValue<int>() ?? worldProcess;

            data["operationId"] = id;
            if ((kind == "start") && (data["status"]?.GetValue<string>() == "started") && (launched is { } pid) && !IsVisible(processId: pid)) {
                note += $" Its World (process {pid}) has exited or is outside this caller's process list. Check puck_worlds in the owning session.";
            }
            data["recalled"] = note;
            List<ContentBlock> content = [new TextContentBlock { Text = $"{answer["text"]?.GetValue<string>()}\n({note})" }];

            if ((answer["image"]?.GetValue<bool>() == true) && File.Exists(path: ImagePath(id: id))) {
                content.Add(item: ImageContentBlock.FromBytes(bytes: File.ReadAllBytes(path: ImagePath(id: id)), mimeType: "image/png"));
            }
            return new(Kind: RecallKind.Found, Recalled: new Recalled(Answer: new CallToolResult { Content = content, IsError = (answer["isError"]?.GetValue<bool>() ?? false), StructuredContent = JsonElement.Parse(json: data.ToJsonString()) }, Pending: false));
        }
        if (active) {
            var data = new JsonObject { ["status"] = "pending", ["operationId"] = id, ["record"] = RecordPath(id: id), ["kind"] = kind, ["stage"] = "running in another session", ["recalled"] = $"{note} That adapter still runs it; this wait reads its record." };

            return new(Kind: RecallKind.Found, Recalled: new Recalled(Answer: new CallToolResult { Content = [new TextContentBlock { Text = $"pending {id} {kind}: running in the session of adapter process {adapter}" }], IsError = false, StructuredContent = JsonElement.Parse(json: data.ToJsonString()) }, Pending: true));
        }
        var lost = $"Operation {id} ({kind}: {record["summary"]?.GetValue<string>()}) has no active writer and no recorded outcome from adapter process {adapter}." +
            ((kind == "relay")
                ? " The relay is unaffected; follow it again with puck_wait or puck agents wait --relay."
                : ((worldProcess is { } world)
                    ? (IsVisible(processId: world) ? $" Its World (process {world}) still runs: read its `host.log last 20` and the state the operation changes before retrying." : $" Its World (process {world}) has exited or is outside this caller's process list.")
                    : string.Empty));
        var unknown = new JsonObject { ["status"] = ((kind is "start" or "relay") ? "refused" : "unknown"), ["operationId"] = id, ["output"] = lost, ["isError"] = true, ["recalled"] = note };

        return new(Kind: RecallKind.Found, Recalled: new Recalled(Answer: new CallToolResult { Content = [new TextContentBlock { Text = lost }], IsError = true, StructuredContent = JsonElement.Parse(json: unknown.ToJsonString()) }, Pending: false));
    }
    private static bool IsVisible(int processId) {
        if (processId <= 0) { return false; }
        try {
            using var process = System.Diagnostics.Process.GetProcessById(processId: processId);

            return !process.HasExited;
        } catch (Exception error) when ((error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)) {
            return false;
        }
    }
    // Keeps the newest records, deleting the oldest beyond the bound with their images.
    private void Prune() {
        try {
            if (!System.IO.Directory.Exists(path: m_directory)) { return; }
            var records = new DirectoryInfo(path: m_directory).GetFiles(searchPattern: "*.json");

            foreach (var stale in records.OrderByDescending(keySelector: static file => file.LastWriteTimeUtc).Skip(count: RecordedOperations)) {
                var id = Path.GetFileNameWithoutExtension(path: stale.Name);

                if (m_operations.ContainsKey(key: id)) { continue; }
                // A long wait in a different session can be older than hundreds of completed commands.
                var observed = stale.LastWriteTimeUtc;
                if (IsActive(id: id)) { continue; }
                // The operation could have published its answer since enumeration.
                stale.Refresh();
                if (!stale.Exists || (observed != stale.LastWriteTimeUtc)) { continue; }
                _ = FileRemoval.TryDelete(path: stale.FullName);
                _ = FileRemoval.TryDelete(path: ImagePath(id: id));
                _ = FileRemoval.TryDelete(path: ActivePath(id: id));
            }
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or JsonException)) { }
    }
}
