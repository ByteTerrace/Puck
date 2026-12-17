using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Diagnostics;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Puck.Abstractions;

namespace Puck.Mcp;

/// <summary>A session's stable stdio endpoint. Activated releases serve new calls; superseded workers drain once
/// their calls, Worlds and pending operations end. Every remaining worker drains when the client closes the session.</summary>
public static class OperatorMcpFront {
    private static readonly JsonTypeInfo<ListToolsResult> ToolListType = (JsonTypeInfo<ListToolsResult>)McpJsonUtilities.DefaultOptions.GetTypeInfo(type: typeof(ListToolsResult));
    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(seconds: 2);

    private sealed class Worker(McpClient client, Func<Task> stop, Task exited) {
        public readonly McpClient Client = client;
        public readonly Func<Task> Stop = stop;
        // Completes when the worker's process ends: the one fact that says a worker is dead, whatever its transport does.
        public readonly Task Exited = exited;

        public int Calls;
        public JsonElement[] Pending = [];
        public ListToolsResult? Tools;
    }

    /// <summary>Starts each worker from the exact entry assembly selected for its version.</summary>
    public static Task RunAsync(Stream input, Stream output, string[] arguments,
        Func<CancellationToken, Task<string>> activate, CancellationToken cancellationToken, TimeSpan? toolTimeout = null, Func<CancellationToken, Task<(string Assembly, IDisposable Pin)>>? engine = null) =>
        RunAsync(input, output, activate, toolTimeout: toolTimeout, engine: engine, cancellationToken: cancellationToken, connect: async (assembly, token) => {
            var process = ChildProcess.StartRedirected(arguments: [assembly, .. arguments], fileName: "dotnet");
            var recent = new Queue<string>();
            var release = new CancellationTokenSource();
            var errors = ForwardErrors(reader: ChildProcess.OpenOutputReader(reader: process.StandardError, release: release.Token), recent: recent);
            McpClient client;

            try {
                client = await McpClient.CreateAsync(new StreamClientTransport(serverInput: process.StandardInput.BaseStream, serverOutput: process.StandardOutput.BaseStream),
                    new() {
                        ClientInfo = new() { Name = "puck-operator-front", Version = "1.0.0" },
                        ProtocolVersion = "2025-11-25",
                        DiscoverProbeTimeout = Timeout.InfiniteTimeSpan,
                    }, cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
            } catch (Exception error) {
                // A dying worker's output can end before its exit is observed; the code is read before StopWorker disposes it.
                _ = await Task.WhenAny(process.WaitForExitAsync(cancellationToken: CancellationToken.None), Task.Delay(delay: ExitGrace, cancellationToken: CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
                int? exitCode = (process.HasExited ? process.ExitCode : null);

                await StopWorker(client: null, errors: errors, process: process, release: release).ConfigureAwait(continueOnCapturedContext: false);
                if ((error is OperationCanceledException) && token.IsCancellationRequested) { throw; }
                // The transport only knows the stream ended or the handshake timed out; the worker says why on
                // standard error (a launch refusal, a registration refusal, a crash), which the client never sees otherwise.
                string said;

                lock (recent) { said = string.Join(separator: " | ", values: recent); }
                throw new IOException(message: $"{error.Message.TrimEnd('.')}. The worker {((exitCode is { } code) ? $"exited with code {code}" : "did not answer and was stopped")}; " +
                    ((said.Length == 0) ? "it wrote nothing to standard error." : $"its last standard error: {said}"), innerException: error);
            }
            return (client, () => StopWorker(client: client, errors: errors, process: process, release: release), process.WaitForExitAsync());
        });
    /// <summary>Serves a stable endpoint over owned SDK worker connections. The factory supplies the connection, a
    /// shutdown operation that drains and disposes it, including its transport, and a task that completes when the
    /// worker's process ends. A call whose worker ends answers a named error result and retires that worker, and a
    /// worker found ended is replaced before the next call reaches it.</summary>
    /// <param name="input">The session's JSON-RPC input.</param>
    /// <param name="output">The session's JSON-RPC output. A reply waits for the client to drain it however long that takes;
    /// only a write the client's end refuses, or the end of <paramref name="input"/>, ends the session.</param>
    /// <param name="activate">Resolves the activated release on each new call.</param>
    /// <param name="engine">Selects and holds the checkout engine only for language calls, outside the routing lock.</param>
    /// <param name="connect">Starts an owned worker for the activated release.</param>
    /// <param name="cancellationToken">Ends the session and drains its workers.</param>
    /// <param name="clock">Drives idle-worker inspection and a failed call's wait for its worker's exit; null uses system time.</param>
    /// <param name="toolTimeout">How long the client waits for one tool call, as its configuration names it, or
    /// <see langword="null"/> for the client's known default. The front decides each waiting call's window from it and
    /// the client's identity, and hands the window to the worker with the call.</param>
    public static async Task RunAsync(Stream input, Stream output, Func<CancellationToken, Task<string>> activate,
        Func<string, CancellationToken, Task<(McpClient Client, Func<Task> Stop, Task Exited)>> connect, CancellationToken cancellationToken,
        TimeProvider? clock = null, TimeSpan? toolTimeout = null, Func<CancellationToken, Task<(string Assembly, IDisposable Pin)>>? engine = null) {
        clock ??= TimeProvider.System;
        var workers = new Dictionary<string, Worker>();
        var owners = new Dictionary<string, Worker>(comparer: StringComparer.OrdinalIgnoreCase);
        // The worker that admitted each operation this session has seen, so a wait or a stop naming it reaches that worker;
        // an id no worker here admitted goes to the current one, which answers from the operation's record.
        var operations = new Dictionary<string, Worker>(comparer: StringComparer.Ordinal);
        JsonElement[] recent = [];
        // Guards the routes below and is never held across a build or a process start, so a call an owner answers passes
        // an activation that waits. An activation, from choosing a release until its worker has connected and become
        // current, holds its own turn instead, and takes the gate inside it.
        var gate = new SemaphoreSlim(initialCount: 1);
        var activating = new SemaphoreSlim(initialCount: 1);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: cancellationToken);
        using var bounded = new BoundedMcpInput(ended: lifetime.Cancel, input: input);
        await using var transport = new WholeReplyMcpTransport(bounded, output, bounded.Fail, lifetime.Token);
        using var interrupt = lifetime.Token.Register(callback: () => { bounded.Dispose(); output.Dispose(); });
        McpServer? endpoint = null;
        string? current = null;
        string? compiler = null;
        JsonElement? lastListed = null;

        // The checkout services and tool definitions are fixed for a worker's lifetime. Listing and
        // activation share one turn, so a concurrent list cannot overwrite a newer baseline.
        async Task<ListToolsResult> ToolsAsync(Worker worker, CancellationToken token) {
            if (worker.Tools is not null) { return worker.Tools; }
            var tools = await Forward(call: () => worker.Client.ListToolsAsync(cancellationToken: token).AsTask(), worker: worker).ConfigureAwait(continueOnCapturedContext: false);

            return worker.Tools = new ListToolsResult { Tools = [.. tools.Select(selector: tool => tool.ProtocolTool)] };
        }

        async Task<T> Gated<T>(Func<T> act, CancellationToken token) {
            await gate.WaitAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
            try { return act(); } finally { gate.Release(); }
        }
        // Ends a call on a worker, after which the sweep may retire it.
        Task Leave(Worker worker) => Gated(act: () => worker.Calls--, token: CancellationToken.None);
        // Returns the release's connected worker with one call counted on it. The caller holds the activation turn.
        async Task<Worker> Active(CancellationToken token, string? engineAssembly = null) {
            string version;

            // A build that cannot activate leaves the session on the release that serves it, with every World it owns
            // still reachable; only a session with no live worker yet has nothing to fall back on.
            try { version = engineAssembly ?? await activate(token).ConfigureAwait(continueOnCapturedContext: false); } catch (Exception error) when ((engineAssembly is null) && Faulted(error: error, token: token)) {
                if (await Gated(act: () => (((current is not null) && workers.TryGetValue(key: current, value: out var serving) && !serving.Exited.IsCompleted) ? current : null), token: token).ConfigureAwait(continueOnCapturedContext: false) is not { } kept) { throw; }
                AdapterLog.Write(line: $"[mcp.worker] kept release {kept}: {error.Message}");
                version = kept;
            }

            var (worker, ended) = await Gated<(Worker? Live, Worker? Ended)>(act: () => {
                if (!workers.TryGetValue(key: version, value: out var known)) { return default; }
                if (known.Exited.IsCompleted) {
                    Detach(worker: known);
                    return (null, known);
                }
                known.Calls++;
                return (known, null);
            }, token: token).ConfigureAwait(continueOnCapturedContext: false);

            if (ended is not null) { await StopQuietly(version: version, worker: ended).ConfigureAwait(continueOnCapturedContext: false); }
            if (worker is null) {
                var connection = await connect(version, token).ConfigureAwait(continueOnCapturedContext: false);

                worker = new Worker(client: connection.Client, exited: connection.Exited, stop: connection.Stop) { Calls = 1 };
                // Once connected, the worker is the session's to stop, so a cancelled call cannot lose it here.
                _ = await Gated(act: () => workers.TryAdd(key: version, value: worker), token: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
            }
            try {
                if ((engineAssembly is null) && (current != version) && (lastListed is { } previous) && (endpoint is not null)) {
                    var tools = await ToolsAsync(worker: worker, token: token).ConfigureAwait(continueOnCapturedContext: false);

                    if (!JsonElement.DeepEquals(previous, JsonSerializer.SerializeToElement(value: tools, jsonTypeInfo: ToolListType))) {
                        await endpoint.SendNotificationAsync(cancellationToken: token, method: NotificationMethods.ToolListChangedNotification).ConfigureAwait(continueOnCapturedContext: false);
                    }
                }
                _ = await Gated(act: () => ((engineAssembly is null) ? (current = version) : (compiler = version)), token: token).ConfigureAwait(continueOnCapturedContext: false);
                return worker;
            } catch {
                await Leave(worker: worker).ConfigureAwait(continueOnCapturedContext: false);
                throw;
            }
        }
        // The worker that started the World or admitted the operation a call names, with the call counted on it.
        Worker? Owner(CallToolRequestParams parameters) {
            string? Named(string key) => (((parameters.Arguments?.TryGetValue(key: key, value: out var value) == true) && (value.ValueKind == JsonValueKind.String)) ? value.GetString() : null);
            var stops = (parameters.Name == "puck_world_stop");

            if (((stops || (parameters.Name == "puck_wait")) && (Named(key: "operationId") is { } operation) && operations.TryGetValue(key: operation, value: out var owner)) ||
                (stops && (Named(key: "world") is { } world) && owners.TryGetValue(key: world, value: out owner))) {
                owner.Calls++;
                return owner;
            }
            return null;
        }
        // A handler's fault is answered by name instead of escaping to the SDK's anonymous internal error. A worker's own
        // protocol error is forwarded unchanged, and the session's own cancellation still ends the call.
        static bool Faulted(Exception error, CancellationToken token) => !((error is McpProtocolException) || ((error is OperationCanceledException) && token.IsCancellationRequested));
        static string Activation(Exception error, string what) => $"{what}: activating the current release's worker failed, so the call reached no worker: {error.Message}";
        static CallToolResult Fault(string text) => new() { Content = [new TextContentBlock { Text = $"puck-operator: {text}" }], IsError = true };
        // Removes a worker from every route; the caller holds the gate. Returns the version it served, or null when an
        // earlier fault already removed it.
        string? Detach(Worker worker) {
            var version = workers.FirstOrDefault(predicate: entry => (entry.Value == worker)).Key;

            if (version is not null) { workers.Remove(key: version); }
            foreach (var key in owners.Where(predicate: entry => (entry.Value == worker)).Select(selector: entry => entry.Key).ToArray()) { owners.Remove(key: key); }
            foreach (var key in operations.Where(predicate: entry => (entry.Value == worker)).Select(selector: entry => entry.Key).ToArray()) { operations.Remove(key: key); }
            return version;
        }
        static async Task StopQuietly(Worker worker, string? version) {
            try { await worker.Stop().ConfigureAwait(continueOnCapturedContext: false); }
            catch (Exception stop) { AdapterLog.Write(line: $"[mcp.worker] retire {version}: {stop.Message}"); }
        }
        // A worker whose process ended is retired, so the next call starts a fresh one instead of reaching the dead one;
        // a call that failed while its worker still runs leaves the worker, which may own Worlds and pending starts.
        async Task<string> Failure(Worker worker, string what, string why) {
            // A dying worker's output can end before its exit is observed, so a failed call waits a moment for the exit.
            _ = await Task.WhenAny(worker.Exited, Task.Delay(delay: ExitGrace, timeProvider: clock)).ConfigureAwait(continueOnCapturedContext: false);
            if (!worker.Exited.IsCompleted) { return $"{what}: its worker failed the call and still runs: {why}"; }

            string? version;

            await gate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
            try { version = Detach(worker: worker); } finally { gate.Release(); }
            if (version is not null) { await StopQuietly(version: version, worker: worker).ConfigureAwait(continueOnCapturedContext: false); }
            return $"{what}: the worker for release {version ?? "(already retired)"} exited and was retired, so the next call starts a fresh one: {why}";
        }
        // Runs a call against its worker, answering as soon as the worker's process ends if that comes first: a request
        // sent to a dead worker is otherwise never answered.
        async Task<T> Forward<T>(Worker worker, Func<Task<T>> call) {
            var running = call();

            if (await Task.WhenAny(running, worker.Exited).ConfigureAwait(continueOnCapturedContext: false) != running) {
                running.Observe();
                throw new IOException(message: "the worker's process exited before it answered");
            }
            return await running.ConfigureAwait(continueOnCapturedContext: false);
        }
        void Route(string id, Worker worker) {
            // An id no longer routed to a live worker still answers from its record.
            if ((operations.Count >= 1024) && !operations.ContainsKey(key: id)) { operations.Remove(key: operations.Keys.First()); }
            operations[id] = worker;
        }
        void Record(Worker worker, CallToolResult result) {
            // Reading another session's start record grants neither ownership nor a route to stop that World.
            if ((result.StructuredContent is not { } data) || data.TryGetProperty(propertyName: "recalled", value: out _)) { return; }
            var status = (data.TryGetProperty(propertyName: "status", value: out var state) ? state.GetString() : null);

            if (data.TryGetProperty(propertyName: "operationId", value: out var id) && (id.ValueKind == JsonValueKind.String)) {
                Route(id: id.GetString()!, worker: worker);
            }
            if (status == "started") {
                if (data.TryGetProperty(propertyName: "processId", value: out var pid)) { owners[pid.ToString()] = worker; }
                if (data.TryGetProperty(propertyName: "world", value: out var reached) && (reached.ValueKind == JsonValueKind.Object) &&
                    reached.TryGetProperty(propertyName: "attachmentId", value: out var attachment)) { owners[attachment.GetString()!] = worker; }
            }
        }
        // A client may have lost even the operation id. Keep the same bounded discovery window after a build
        // switch, including after the worker retires. The records themselves remain the source of the answers.
        // Keep the entries as JSON so a newer worker's extra fields pass through an older front.
        void Remember(Worker worker, JsonElement entries) {
            static string Id(JsonElement entry) => entry.GetProperty(propertyName: "operationId").GetString()!;
            static bool Pending(JsonElement entry) => (entry.GetProperty(propertyName: "status").GetString() == "pending");
            static DateTimeOffset Ended(JsonElement entry) => (entry.TryGetProperty(propertyName: "endedUtc", value: out var time) ? time.GetDateTimeOffset() : default);

            worker.Pending = [.. entries.EnumerateArray().Where(predicate: Pending)];
            foreach (var entry in entries.EnumerateArray()) { Route(id: Id(entry: entry), worker: worker); }
            recent = [.. entries.EnumerateArray().Where(predicate: static entry => !Pending(entry: entry))
                .Concat(second: recent).DistinctBy(keySelector: Id, comparer: StringComparer.Ordinal)
                .OrderByDescending(keySelector: Ended).Take(count: OperatorOperations.ListedEnded)];
        }
        async Task InspectAsync(Worker? listing = null) {
            KeyValuePair<string, Worker>[] previous;

            await gate.WaitAsync(cancellationToken: lifetime.Token).ConfigureAwait(continueOnCapturedContext: false);
            try {
                previous = [.. workers.Where(predicate: entry => ((listing is null)
                    ? ((entry.Key != current) && (entry.Key != compiler) && (entry.Value.Calls == 0))
                    : (entry.Value != listing)))];
                foreach (var entry in previous) { entry.Value.Calls++; }
            } finally { gate.Release(); }
            foreach (var (version, worker) in previous) {
                var retired = false;

                try {
                    // The backend accounts for starts admitted despite a lost/cancelled front response, and for
                    // Worlds that have exited without a stop call. The sweep checks idle workers only. An explicit
                    // listing also asks busy workers, whose puck_worlds never waits behind their long operations.
                    var result = await Forward(worker: worker, call: () => worker.Client.CallToolAsync("puck_worlds", cancellationToken: lifetime.Token).AsTask()).ConfigureAwait(continueOnCapturedContext: false);

                    await gate.WaitAsync(cancellationToken: lifetime.Token).ConfigureAwait(continueOnCapturedContext: false);
                    try {
                        if ((result.StructuredContent is { } data) && (workers.GetValueOrDefault(key: version) == worker)) {
                            // A worker lists only its own Worlds as started, and its own operations.
                            var owned = 0;
                            Remember(worker: worker, entries: data.GetProperty(propertyName: "operations"));

                            foreach (var key in owners.Where(predicate: entry => (entry.Value == worker)).Select(selector: entry => entry.Key).ToArray()) { owners.Remove(key: key); }
                            foreach (var world in data.GetProperty(propertyName: "worlds").EnumerateArray()) {
                                if (!(world.TryGetProperty(propertyName: "started", value: out var started) && started.GetBoolean())) { continue; }
                                owned++;
                                owners[world.GetProperty(propertyName: "processId").ToString()] = worker;
                                if (world.TryGetProperty(propertyName: "attachmentId", value: out var attachment) && (attachment.ValueKind == JsonValueKind.String)) {
                                    owners[attachment.GetString()!] = worker;
                                }
                            }
                            if ((listing is null) && (current != version) && (compiler != version) && (worker.Calls == 1) && (owned == 0) && (worker.Pending.Length == 0)) {
                                // Every ended operation's answer stands in its record, which any worker reads, so the
                                // routes to this one are dropped with it and nothing it ran is lost.
                                retired = true;
                                Detach(worker: worker);
                            }
                        }
                    } finally { gate.Release(); }
                } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; } catch (Exception error) {
                    // A failed inspection is no evidence of no ownership: keep the worker until a later read or EOF.
                    AdapterLog.Write(line: $"[mcp.worker] inspect {version}: {error.Message}");
                } finally {
                    await gate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
                    try { worker.Calls--; } finally { gate.Release(); }
                    if (retired) {
                        try { await worker.Stop().ConfigureAwait(continueOnCapturedContext: false); }
                        catch (Exception error) { AdapterLog.Write(line: $"[mcp.worker] retire {version}: {error.Message}"); }
                    }
                }
            }
        }
        async Task SweepAsync() {
            using var timer = new PeriodicTimer(period: TimeSpan.FromSeconds(seconds: 1), timeProvider: clock);

            try {
                while (await timer.WaitForNextTickAsync(cancellationToken: lifetime.Token).ConfigureAwait(continueOnCapturedContext: false)) { await InspectAsync().ConfigureAwait(continueOnCapturedContext: false); }
            } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }
        await using var server = McpServer.Create(transport, new McpServerOptions {
            ServerInfo = new() { Name = "puck-operator", Version = "1.0.0" },
            Capabilities = new() { Tools = new() { ListChanged = true } },
            ServerInstructions = OperatorMcpServer.Instructions,
            Filters = new() {
                Request = new() { CallToolFilters = [OperatorMcpServer.Progress(clock: clock)] },
                Message = new() {
                    IncomingFilters = [next => (context, token) => {
                bounded.MessageConsumed(); OperatorMcpJson.ValidateParameters(message: context.JsonRpcMessage); return next(context, token);
            }],
                },
            },
            Handlers = new() {
                ListToolsHandler = async (_, token) => {
                    await activating.WaitAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
                    try {
                        var worker = await Active(token: token).ConfigureAwait(continueOnCapturedContext: false);

                        try {
                            var tools = await ToolsAsync(worker: worker, token: token).ConfigureAwait(continueOnCapturedContext: false);

                            lastListed = JsonSerializer.SerializeToElement(value: tools, jsonTypeInfo: ToolListType);
                            return tools;
                        } finally { await Leave(worker: worker).ConfigureAwait(continueOnCapturedContext: false); }
                    } catch (Exception error) when (Faulted(error: error, token: token)) {
                        throw new McpProtocolException(errorCode: McpErrorCode.InternalError, message: $"puck-operator: {Activation(error: error, what: "tools/list")}");
                    } finally { activating.Release(); }
                },
                CallToolHandler = async (context, token) => {
                    var parameters = context.Params!;
                    Worker worker;
                    (string Assembly, IDisposable Pin)? selected = null;

                    // An engine publish can queue behind a build lease, so it runs before this call's turn to activate. A
                    // wait or a stop its owner answers needs no release activated, so a build never delays it.
                    try {
                        if ((engine is not null) && (parameters.Name is "puck_compile" or "puck_library" or "puck_test")) {
                            selected = await engine(token).ConfigureAwait(continueOnCapturedContext: false);
                        }
                        if (await Gated(act: () => Owner(parameters: parameters), token: token).ConfigureAwait(continueOnCapturedContext: false) is { } owner) {
                            worker = owner;
                        } else {
                            await activating.WaitAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
                            try { worker = await Active(token: token, engineAssembly: selected?.Assembly).ConfigureAwait(continueOnCapturedContext: false); } finally { activating.Release(); }
                        }
                    } catch (Exception error) when (Faulted(error: error, token: token)) {
                        return Fault(text: Activation(error: error, what: parameters.Name));
                    } finally { selected?.Pin.Dispose(); }
                    try {
                        CallToolResult result;

                        // A waiting call's window is the front's to decide: the worker sees only the front, never the
                        // client whose own limit the window must stay under. Strip any progress token so only the front
                        // emits progress notifications for the request.
                        var meta = ((parameters.Meta?.DeepClone() as JsonObject) ?? []);
                        _ = meta.Remove(propertyName: "progressToken");

                        if (OperatorCallWindow.Waits(tool: parameters.Name)) {
                            meta[OperatorCallWindow.MetaKey] = (long)OperatorCallWindow.Of(parameters: parameters, own: OperatorCallWindow.For(
                                client: OperatorCallWindow.ClientOf(parameters: parameters, session: context.Server.ClientInfo), configured: toolTimeout)).TotalMilliseconds;
                        }
                        try {
                            result = await Forward(call: () => worker.Client.CallToolAsync(new CallToolRequestParams { Arguments = parameters.Arguments, Meta = meta, Name = parameters.Name },
                                cancellationToken: token).AsTask(), worker: worker).ConfigureAwait(continueOnCapturedContext: false);
                        } catch (Exception error) when (Faulted(error: error, token: token)) {
                            return Fault(text: await Failure(what: parameters.Name, why: error.Message, worker: worker).ConfigureAwait(continueOnCapturedContext: false));
                        }

                        if ((parameters.Name == "puck_worlds") && (result.StructuredContent is not null)) {
                            await InspectAsync(listing: worker).ConfigureAwait(continueOnCapturedContext: false);
                        }
                        await gate.WaitAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
                        try {
                            Record(worker, result);
                            // A World an earlier release's worker started is this session's too, though the current
                            // worker lists it as foreign; the listing's text is its JSON, so both are rewritten.
                            if ((parameters.Name == "puck_worlds") && (result.StructuredContent is { } data)) {
                                var listed = JsonNode.Parse(data.GetRawText())!;

                                Remember(worker: worker, entries: data.GetProperty(propertyName: "operations"));
                                var combined = new JsonArray();
                                foreach (var operation in workers.Values.SelectMany(selector: static backend => backend.Pending).Concat(second: recent)) {
                                    combined.Add(item: JsonNode.Parse(json: operation.GetRawText()));
                                }
                                listed["operations"] = combined;
                                foreach (var entry in listed["worlds"]!.AsArray()) {
                                    if (owners.ContainsKey(key: entry!["processId"]!.ToString())) { entry["started"] = true; }
                                }
                                var json = listed.ToJsonString();

                                result.StructuredContent = JsonElement.Parse(json);
                                result.Content = [new TextContentBlock { Text = json }];
                            }
                        } finally { gate.Release(); }
                        return result;
                    } finally { await Leave(worker: worker).ConfigureAwait(continueOnCapturedContext: false); }
                },
            },
        });

        endpoint = server;
        var sweep = SweepAsync();

        try { await server.RunAsync(cancellationToken: lifetime.Token).ConfigureAwait(continueOnCapturedContext: false); } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { } finally {
            await lifetime.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
            try { await sweep.ConfigureAwait(continueOnCapturedContext: false); }
            finally {
                try { await Task.WhenAll(tasks: workers.Values.Select(selector: worker => worker.Stop())).ConfigureAwait(continueOnCapturedContext: false); }
                finally {
                    activating.Dispose();
                    gate.Dispose();
                }
            }
        }
        if (bounded.Failure is { } failure) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(source: failure).Throw(); }
    }

    // Forwards a worker's standard error to the session's, keeping the last few lines for a failure to name. It owns the
    // reader, which ChildProcess.OpenOutputReader opened, and disposes it once the read ends.
    private static async Task ForwardErrors(StreamReader reader, Queue<string> recent) {
        using var errors = reader;

        while (await errors.ReadLineAsync().ConfigureAwait(continueOnCapturedContext: false) is { } line) {
            Console.Error.WriteLine(value: line);
            if (line.Length == 0) { continue; }
            lock (recent) {
                if (recent.Count == 4) { _ = recent.Dequeue(); }
                recent.Enqueue(item: line);
            }
        }
    }
    // Closes the worker's input, kills its tree after the grace, then ends the error forwarder through the shared post-exit
    // drain, so a process that inherited the pipe cannot hold shutdown open, and only then disposes the process.
    private static async Task StopWorker(McpClient? client, Process process, Task errors, CancellationTokenSource release) {
        try {
            ChildProcess.CloseInput(input: process.StandardInput);
            try { await process.WaitForExitAsync().WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 30)).ConfigureAwait(continueOnCapturedContext: false); } catch (TimeoutException) {
                if (!process.HasExited) { process.Kill(entireProcessTree: true); }
                await process.WaitForExitAsync().ConfigureAwait(continueOnCapturedContext: false);
            }
            await ChildProcess.DrainAfterExitAsync(clock: TimeProvider.System, pumps: [errors], release: release).ConfigureAwait(continueOnCapturedContext: false);
        } finally {
            try { if (client is not null) { await client.DisposeAsync().ConfigureAwait(continueOnCapturedContext: false); } } finally {
                process.Dispose();
                release.Dispose();
            }
        }
    }
}
