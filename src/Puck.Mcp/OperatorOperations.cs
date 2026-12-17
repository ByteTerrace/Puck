using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using ModelContextProtocol.Protocol;

using Puck.Confinement;
using Puck.Hosting;

namespace Puck.Mcp;

/// <summary>One unit of work the Operator adapter dispatched: a World start, console script, capture, test run or relay wait. Its id is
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
    /// <summary>Gets what the operation is: <c>start</c>, <c>exec</c>, <c>capture</c>, <c>test</c> or <c>relay</c>.</summary>
    public string Kind { get; }
    /// <summary>Gets what the operation does, in one line: its script's first line, or the document it starts.</summary>
    public string Summary { get; }
    /// <summary>Gets when the operation was admitted, on the registry's clock.</summary>
    public long Begun { get; }
    /// <summary>When the answer became available, for ordering recent results across workers. Read after completion.</summary>
    public DateTimeOffset EndedUtc;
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
    /// <summary>Gets how a World's later report of this operation becomes its answer, given why its session closed, or
    /// <see langword="null"/> for an operation no World reports on.</summary>
    public Func<ControlResponse, string?, CallToolResult>? Shape { get; init; }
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
/// records say so. An operation that ended without its World's answer (its own deadline, a cancel, a lost session) is
/// not left unknown: the World keeps what each operation came to under the same id, so this asks it, at the end and again
/// on every later wait until it can tell.
/// </summary>
internal sealed class OperatorOperations : IDisposable {
    /// <summary>The format of the records this build writes. It is raised when a build of the format before would misread a
    /// record, never for a member it can ignore; this build reads every format up to it, a record that names none being
    /// format 1, and refuses a later one by naming the build that wrote it.</summary>
    internal const int Format = 1;
    // Completed operations kept in memory for their answers, images included.
    private const int RetainedOperations = 256;
    // Records kept on disk across every session of the user, oldest pruned first.
    private const int RecordedOperations = 512;
    // The most recently ended operations puck_worlds lists beside the pending ones.
    internal const int ListedEnded = 8;
    private static readonly TimeSpan AdapterCheck = TimeSpan.FromSeconds(seconds: 30);
    // How long an operation that ended without its World's answer waits for the World to report it before it ends
    // unknown. A running pump reports in its next drain; a line waiting on a paused World's tick does not.
    private static readonly TimeSpan ReportPatience = TimeSpan.FromSeconds(seconds: 5);

    private readonly TimeProvider m_clock;
    private readonly string m_directory;
    private readonly ConcurrentDictionary<string, OperatorOperation> m_operations = new(comparer: StringComparer.Ordinal);
    private readonly CancellationTokenSource m_shutdown = new();
    private readonly Lock m_admission = new();
    private int m_disposed;
    private readonly Func<string, string, TimeSpan, CancellationToken, Task<ControlResponse?>>? m_outcome;
    // The revision this build was made from, which a record names its writer by.
    private static readonly string Revision = (BuildStamp.Running is { Known: true } stamp) ? $"{stamp.Revision}{(stamp.Dirty ? $" dirty:{stamp.Tree}" : string.Empty)}" : string.Empty;
    private readonly DateTimeOffset m_sessionStarted = new(dateTime: System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime());

    /// <summary>Initializes a new instance of the <see cref="OperatorOperations"/> class.</summary>
    /// <param name="directory">The directory the operation records live in.</param>
    /// <param name="clock">The clock elapsed times and windows run on.</param>
    /// <param name="outcome">Asks a World, by attachment id, what an operation came to, waiting at most the given time
    /// (<see cref="OperatorAttachment.OutcomeAsync"/>); <see langword="null"/> when no World can be asked.</param>
    public OperatorOperations(string directory, TimeProvider clock, Func<string, string, TimeSpan, CancellationToken, Task<ControlResponse?>>? outcome = null) {
        m_clock = clock;
        m_directory = directory;
        m_outcome = outcome;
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
    /// <param name="shape">Shapes the World's later report of the operation as its answer, given why its session closed;
    /// <see langword="null"/> for work no World reports on.</param>
    /// <returns>The admitted operation.</returns>
    public OperatorOperation Admit(string kind, string summary, Func<OperatorOperation, CancellationToken, Task<CallToolResult>> run, OperatorMcpWorldRef? world = null, bool inline = false, string stage = "running", Func<ControlResponse, string?, CallToolResult>? shape = null) {
        ObjectDisposedException.ThrowIf(condition: (Volatile.Read(location: ref m_disposed) != 0), instance: this);
        OperatorOperation operation;

        lock (m_admission) {
            foreach (var old in m_operations.Values.Where(predicate: static entry => entry.Work.IsCompleted).OrderBy(keySelector: static entry => entry.EndedUtc)
                .Take(count: Math.Max(val1: 0, val2: ((m_operations.Count + 1) - RetainedOperations)))) {
                if (m_operations.TryRemove(key: old.Id, value: out var removed)) { removed.Stop.Dispose(); }
            }
            operation = new OperatorOperation(begun: m_clock.GetTimestamp(), id: Guid.NewGuid().ToString(format: "N"), kind: kind,
                stop: CancellationTokenSource.CreateLinkedTokenSource(token: m_shutdown.Token), summary: summary) { Shape = shape, Stage = stage, World = world };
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
                var ended = m_shutdown.IsCancellationRequested;

                result = ((operation.Kind == "relay")
                    ? Ended(operation: operation, output: $"Wait cancelled. The relay is unaffected. Follow it again with puck_wait relay={operation.Summary}.", refused: true)
                    : operation.Stage.StartsWith(comparisonType: StringComparison.Ordinal, value: "queued")
                    ? Ended(operation: operation, output: $"Operation {operation.Id} was cancelled while {operation.Stage}, so nothing ran.", refused: true)
                    : (operation.Kind == "test")
                    ? Ended(operation: operation, output: "Test run cancelled. The Worlds it had started finish on their own and its verdict is dropped; the next run waits for them.", refused: true)
                    : Ended(closed: (ended ? "its session ended" : "it was cancelled"), operation: operation, output: (ended
                        ? $"Operation {operation.Id} was cancelled when its session ended; work it had already dispatched may have applied. While its World runs, puck_wait asks it what each line came to."
                        : $"Operation {operation.Id} was cancelled; work it had already dispatched may have applied, so inspect state before retrying.")));
            } catch (Exception error) {
                result = Ended(operation: operation, output: $"Operation {operation.Id} failed: {error.Message}");
            }
            // A session that is ending asks nothing: its records say so, and a later wait asks the World.
            if (!m_shutdown.IsCancellationRequested) {
                result = (await ReportedAsync(answer: result, cancellationToken: m_shutdown.Token, id: operation.Id, patience: ReportPatience, shape: operation.Shape, world: operation.World).ConfigureAwait(continueOnCapturedContext: false) ?? result);
            }
            result = Stamped(id: operation.Id, result: result);
            Persist(operation: operation, result: result);
            operation.EndedUtc = m_clock.GetUtcNow();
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
        var begun = m_clock.GetTimestamp();
        TimeSpan Left() {
            var left = (window - m_clock.GetElapsedTime(startingTimestamp: begun));

            return ((left > TimeSpan.Zero) ? left : TimeSpan.Zero);
        }

        if (m_operations.TryGetValue(key: id, value: out var held)) {
            var answer = await AwaitAsync(cancellationToken: cancellationToken, operation: held, window: window).ConfigureAwait(continueOnCapturedContext: false);

            if (!Unknown(answer: answer)) { return answer; }
            // A shell or another session may have obtained the verdict since this worker's first report.
            var recovered = FinalRecord(id: id) ?? await RecoverAsync(answer: answer, world: held.World, held: held, record: null).ConfigureAwait(continueOnCapturedContext: false);

            if (!Unknown(answer: recovered)) { held.Work = Task.FromResult(result: recovered); }
            return recovered;
        }
        if ((id.Length != 32) || !id.All(predicate: char.IsAsciiHexDigitLower)) { return null; }
        using var signal = new DirectoryChangeSignal(filter: $"{id}.json");
        var seen = false;
        var transientErrors = 0;

        while (true) {
            var state = RecallState(id: id);

            if ((state.Kind == RecallKind.Missing) && !seen) { return null; }
            if (state.Kind == RecallKind.LaterFormat) { return state.Recalled!.Value.Answer; }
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
            var left = Left();
            if (!recalled.Pending) {
                if (!Unknown(answer: recalled.Answer)) { return recalled.Answer; }
                return await RecoverAsync(answer: recalled.Answer, world: recalled.World, held: null, record: recalled.Record).ConfigureAwait(continueOnCapturedContext: false);
            }
            if (left <= TimeSpan.Zero) { return recalled.Answer; }
            signal.Watch(directories: [m_directory]);
            if (signal.TakeChanged()) { continue; }
            var check = (signal.Blind ? TimeSpan.FromSeconds(seconds: 1) : AdapterCheck);
            try {
                await signal.WhenChanged().WaitAsync(cancellationToken: cancellationToken, timeout: ((left < check) ? left : check), timeProvider: m_clock).ConfigureAwait(continueOnCapturedContext: false);
            } catch (TimeoutException) { }
            signal.TakeChanged();
        }

        // Several callers may ask at once, with different deadlines. Only publish a final answer. An in-flight
        // snapshot can arrive after another reader has already recorded the verdict, even in another process.
        async Task<CallToolResult> RecoverAsync(CallToolResult answer, OperatorMcpWorldRef? world, OperatorOperation? held, JsonObject? record) {
            var report = await ReportedAsync(answer: answer, cancellationToken: cancellationToken, id: id, patience: Left(), shape: held?.Shape, world: world).ConfigureAwait(continueOnCapturedContext: false);
            var result = ((report is null) ? answer : Stamped(id: id, result: report));

            if (Unknown(answer: result)) { return (FinalRecord(id: id) ?? result); }
            if (held is not null) {
                Persist(operation: held, result: result);
                return result;
            }
            Record(answer: result, id: id, record: record!);
            return (FinalRecord(id: id) ?? result);
        }
    }
    private static bool Unknown(CallToolResult answer) => ((answer.StructuredContent is { } data) &&
        data.TryGetProperty(propertyName: "status", value: out var status) && status.ValueEquals(text: "unknown"));
    private CallToolResult? FinalRecord(string id) =>
        ((RecallState(id: id) is { Kind: RecallKind.Found, Recalled: { Pending: false, Answer: var answer } }) && !Unknown(answer: answer)) ? answer : null;
    /// <summary>Gets an operation this session holds.</summary>
    /// <param name="id">The operation's id.</param>
    /// <param name="operation">The operation, when this method returns <see langword="true"/>.</param>
    /// <returns>Whether this session holds an operation with the id.</returns>
    public bool TryGet(string id, out OperatorOperation operation) => m_operations.TryGetValue(key: id, value: out operation!);
    /// <summary>The operations still pending, then the few most recently ended, as <c>puck_worlds</c> lists them.</summary>
    /// <returns>Each operation's id, kind, summary, status, stage and seconds since admission.</returns>
    internal OperatorMcpOperationEntry[] Listed() {
        // Classify once. An operation finishing between two enumerations must appear exactly once, and a long
        // operation finishing now must not be buried by the quick calls that started and ended during its wait.
        var all = m_operations.Values.OrderBy(keySelector: static operation => operation.Begun).Select(selector: Entry).ToArray();

        return [
            .. all.Where(predicate: static operation => (operation.Status == "pending")),
            .. all.Reverse().Where(predicate: static operation => (operation.Status != "pending")).OrderByDescending(keySelector: static operation => operation.EndedUtc).Take(count: ListedEnded),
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
            Content = [new TextContentBlock { Text = $"pending {operation.Id} {operation.Kind} {operation.Stage} {elapsed}s. {FollowUp(id: operation.Id)}" }],
            IsError = false,
            StructuredContent = JsonElement.Parse(json: data.ToJsonString()),
        };
    }

    // Some clients expose only text. Include the absolute path even when the JSON already carries it.
    private string FollowUp(string id) => $"Use puck_wait with operationId {id} or run puck mcp wait \"{RecordPath(id: id)}\" once in a shell.";

    // A World as an answer names it: its process, and its attachment once it has one.
    private static JsonObject World(OperatorMcpWorldRef world) {
        var named = new JsonObject { ["processId"] = world.ProcessId };

        if (world.AttachmentId is { } attachment) { named["attachmentId"] = attachment; }
        return named;
    }
    // What the World reports about an operation whose answer is unknown, shaped as its answer; null when the answer is
    // known, or no World can add to it.
    private async Task<CallToolResult?> ReportedAsync(string id, CallToolResult answer, OperatorMcpWorldRef? world, Func<ControlResponse, string?, CallToolResult>? shape, TimeSpan patience, CancellationToken cancellationToken) {
        if ((m_outcome is null) || (world?.AttachmentId is not { } attachment) || (answer.StructuredContent is not { } data) || (Text(data: data, name: "status") != "unknown")) { return null; }
        ControlResponse? response;

        try {
            response = await m_outcome(arg1: attachment, arg2: id, arg3: patience, arg4: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        } catch (OperationCanceledException) when (m_shutdown.IsCancellationRequested) {
            return null;
        }
        if (response is null) { return null; }
        var closed = Text(data: data, name: "closed");

        // A World that cannot tell yet still says what it knows: beside the reason for a lone line, and for a script as
        // each line's own status.
        if ((response.Status == "unknown") && (response.Commands is null)) {
            // If the World has forgotten the request, retain every line of the last report it did give us.
            if (data.TryGetProperty(propertyName: "commands", value: out _)) { return null; }
            var said = $" Its World says: {response.Output}";
            var known = Text(data: data, name: "output");
            var output = (((known?.IndexOf(comparisonType: StringComparison.Ordinal, value: " Its World says: ") ?? -1) is >= 0 and var cut) ? known![..cut] : known);

            return Failed(closed: closed, output: (output + said), status: "unknown");
        }

        return (shape ?? (static (reported, why) => OperatorMcpServer.Answer(closed: why, response: reported)))(arg1: response, arg2: closed);

        static string? Text(JsonElement data, string name) => ((data.TryGetProperty(propertyName: name, value: out var value) && (value.ValueKind == JsonValueKind.String)) ? value.GetString() : null);
    }
    // An operation the work could not answer itself, refused with a reason, in its kind's shape.
    private static CallToolResult Ended(OperatorOperation operation, string output, bool refused = false, string? closed = null) =>
        Failed(closed: closed, output: output, status: ((refused || (operation.Kind is "start" or "test" or "relay")) ? "refused" : "unknown"));
    private static CallToolResult Failed(string status, string output, string? closed) {
        var data = new JsonObject { ["status"] = status, ["output"] = output, ["isError"] = true };

        if (closed is not null) { data["closed"] = closed; }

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
            EndedUtc: ((status == "pending") ? null : operation.EndedUtc),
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
    private readonly record struct Recalled(CallToolResult Answer, bool Pending, JsonObject Record) {
        public OperatorMcpWorldRef? World => ((Record["world"] is JsonObject world) && (world["attachmentId"]?.GetValue<string>() is { } attachment)
            ? new OperatorMcpWorldRef(AttachmentId: attachment, ProcessId: (world["processId"]?.GetValue<int>() ?? 0))
            : null);
    }
    private enum RecallKind { Found, Missing, TransientFailure, LaterFormat }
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
            Record(answer: result, id: operation.Id, record: record);
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) {
            AdapterLog.Write(line: $"[mcp.operations] could not record {operation.Id}: {error.Message}");
        }
    }
    // Writes a record with the answer it holds, if any, and a capture's image beside it, in this build's format.
    private void Record(string id, JsonObject record, CallToolResult? answer) {
        try {
            record["format"] = Format;
            record["writer"] = new JsonObject { ["build"] = Abstractions.PuckPaths.Slashed(path: AppContext.BaseDirectory), ["revision"] = Revision };
            if (answer is not null) {
                var image = answer.Content.OfType<ImageContentBlock>().FirstOrDefault();

                if (image is not null) {
                    using var write = AtomicFile.StageAllBytes(path: ImagePath(id: id), bytes: image.DecodedData.Span);

                    write.Commit();
                }
                record["answer"] = new JsonObject {
                    ["text"] = string.Join(separator: "\n", values: answer.Content.OfType<TextContentBlock>().Select(selector: static block => block.Text)),
                    ["isError"] = (answer.IsError ?? false),
                    ["structuredContent"] = ((answer.StructuredContent is { } data) ? JsonNode.Parse(json: data.GetRawText()) : null),
                    ["image"] = (image is not null),
                };
            }
            using var pending = AtomicFile.StageAllText(contents: record.ToJsonString(), path: RecordPath(id: id));

            pending.Commit();
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or InvalidDataException)) {
            AdapterLog.Write(line: $"[mcp.operations] could not record {id}: {error.Message}");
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
        // Nothing else a later format holds can be trusted to mean what this one's names say.
        if ((record["format"] is { } format) && !((format is JsonValue stated) && stated.TryGetValue<int>(value: out var written) && (written <= Format))) {
            return new(Kind: RecallKind.LaterFormat, Recalled: new Recalled(Answer: LaterFormat(format: format, id: id, record: record), Pending: false, Record: record));
        }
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
            return new(Kind: RecallKind.Found, Recalled: new Recalled(Answer: new CallToolResult { Content = content, IsError = (answer["isError"]?.GetValue<bool>() ?? false), StructuredContent = JsonElement.Parse(json: data.ToJsonString()) }, Pending: false, Record: record));
        }
        if (active) {
            var data = new JsonObject { ["status"] = "pending", ["operationId"] = id, ["record"] = RecordPath(id: id), ["kind"] = kind, ["stage"] = "running in another session", ["recalled"] = $"{note} That adapter still runs it; this wait reads its record." };

            return new(Kind: RecallKind.Found, Recalled: new Recalled(Answer: new CallToolResult { Content = [new TextContentBlock { Text = $"pending {id} {kind}: running in the session of adapter process {adapter}. {FollowUp(id: id)}" }], IsError = false, StructuredContent = JsonElement.Parse(json: data.ToJsonString()) }, Pending: true, Record: record));
        }
        var lost = $"Operation {id} ({kind}: {record["summary"]?.GetValue<string>()}) has no active writer and no recorded outcome from adapter process {adapter}." +
            ((kind == "relay")
                ? " The relay is unaffected; follow it again with puck_wait or puck agents wait --relay."
                : ((worldProcess is { } world)
                    ? (IsVisible(processId: world) ? $" Its World (process {world}) still runs: read its `host.log last 20` and the state the operation changes before retrying." : $" Its World (process {world}) has exited or is outside this caller's process list.")
                    : string.Empty));
        var unknown = new JsonObject { ["status"] = ((kind is "start" or "test" or "relay") ? "refused" : "unknown"), ["operationId"] = id, ["output"] = lost, ["isError"] = true, ["recalled"] = note };

        if (kind is not ("start" or "test" or "relay")) { unknown["closed"] = "the session that ran it ended"; }

        return new(Kind: RecallKind.Found, Recalled: new Recalled(Answer: new CallToolResult { Content = [new TextContentBlock { Text = lost }], IsError = true, StructuredContent = JsonElement.Parse(json: unknown.ToJsonString()) }, Pending: false, Record: record));
    }
    // The refusal of a record a later build wrote: what it is, and the build that reads it. The operation is untouched.
    private CallToolResult LaterFormat(string id, JsonNode format, JsonObject record) {
        var writer = (record["writer"] as JsonObject);
        string Named(string member) => (((writer?[member] is JsonValue value) && value.TryGetValue<string>(value: out var text) && (text.Length > 0)) ? text : "(not named)");
        var output = $"Operation {id} is untouched, but this build cannot read its record: the record is format {format.ToJsonString()} and this build reads formats 1 through {Format}. " +
            $"The build that wrote it, {Named(member: "build")} at revision {Named(member: "revision")}, reads it: ask with puck_wait in the session that runs it, or run puck mcp wait \"{RecordPath(id: id)}\" in a checkout at that revision or later.";
        var data = new JsonObject { ["status"] = "refused", ["operationId"] = id, ["output"] = output, ["isError"] = true, ["recalled"] = $"Written by a later build, in format {format.ToJsonString()}." };

        return new CallToolResult { Content = [new TextContentBlock { Text = output }], IsError = true, StructuredContent = JsonElement.Parse(json: data.ToJsonString()) };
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
