using Puck.Abstractions;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

using Puck.Hosting;
using Puck.Networking;

namespace Puck.Mcp;

/// <summary>Official-SDK stdio adapter for an explicitly trusted local Operator; the session owns Worlds it starts.</summary>
public static class OperatorMcpServer {
    internal const string Instructions = "Trusted local Operator. Activated builds take effect on the next call; started Worlds and pending starts stay owned by this session across updates. Name your World in every call. After an unknown outcome, ask again with puck_wait and the operationId before retrying. Check a .puck edit with puck_compile, whose compile session stays warm, rather than a puck compile process; run a world's test blocks with puck_test, and find a standard-library template or function with puck_library. A World's own log is the console verb host.log (filter with match, last, category, ticks); world.reload answers with its stage costs and work counters; puck_worlds names the adapter build serving the session and its event log. " + OperatorAgents.Lifetime;
    private const string WorldTarget = "Pass world from puck_worlds (attachmentId or processId) on every call. The default attachment can change across updates. After an unknown outcome, ask again with puck_wait and the operationId before retrying. ";
    private const string Ownership = "This session owns its pending starts and started Worlds across adapter updates. ";
    // How a local console call waits, which every console-backed tool's description states.
    private const string Waiting = "Wait for a condition with world.wait (bakes, residency, ready, captures, iteration, until <tick>, or <ticks>): with no seconds a keyword wait holds until its condition holds. The call answers when the operation ends, or answers pending with operationId once its own wait (waitMs, by default just under this client's tool-call limit) ends first; the operation keeps running in order on its World, and puck_wait answers it the moment it ends. Omit timeoutMs to run until completion or cancellation. ";
    internal const string StatusMeanings = "status is completed (returned output or data), submitted (accepted with no output; not an authoritative mutation receipt), refused (error), unknown (a line has not settled, or the World that ran it has exited; puck_wait with its operationId asks the World again), or pending (this call's wait ended first: the operation continues in order on its World, and puck_wait with its operationId answers the moment it ends). closed, when present, says why the operation's session closed before its last line: the World then reports what each line came to, and a line it had not reached never ran. truncated marks output cut at the 1048576-character limit or at the maxBytes of a puck_exec filter. Native JSON returns in data instead of output. A script's commands carry each line by its one-based source line number (the command text is not echoed), and the result names the World (world) only when the call named none.";
    // The longest deadline a remote console-backed call takes, inside the HTTP request's own ceiling.
    internal const int RemoteCallMilliseconds = 120_000;
    // The deadline a remote console-backed call takes: the call is the operation, and its HTTP request bounds both.
    internal static readonly McpParameter RemoteTimeout = McpParameter.Integer(name: "timeoutMs", description: "Deadline in milliseconds; expiry closes the attachment and reports status unknown.", minimum: 1, maximum: RemoteCallMilliseconds, @default: 30_000);
    // The deadline a local console operation takes: the operation's own, which no call's wait shortens.
    internal static readonly McpParameter OperationTimeout = McpParameter.Integer(name: "timeoutMs", description: "The operation's optional deadline in milliseconds. Omit to run until completion or cancellation. At expiry a hold (world.wait) answers what stands. Other unfinished work closes the session and reports each line's outcome.", minimum: 1, maximum: ControlLimits.TimeoutMilliseconds);
    /// <summary>How long a call waits for its operation's answer before answering pending.</summary>
    internal static readonly McpParameter Wait = McpParameter.Integer(name: "waitMs", description: "How long this call waits for the outcome before answering pending with operationId (the operation continues; puck_wait answers the moment it ends). Omitted, just under as long as this client waits for a tool call; 0 answers at once.", minimum: 0, maximum: OperatorCallWindow.MaxMilliseconds);
    // The local selector naming the World a call reaches; a remote call names its attachment instead.
    internal static readonly McpParameter WorldSelector = McpParameter.Text(name: "world", description: "Target World attachmentId or processId from puck_worlds (refused if absent; never falls back). Omitted uses the adapter's current World.");

    private const string WorldProperty = """{"type":"object","properties":{"attachmentId":{"type":"string"},"processId":{"type":"integer"},"document":{"type":"string"},"startedUtc":{"type":"string"}},"required":["attachmentId","processId","startedUtc"],"additionalProperties":false}""";
    private const string WorldRefProperty = """{"type":"object","description":"The World the call reached; present only when the call named none.","properties":{"attachmentId":{"type":"string"},"processId":{"type":"integer"}},"required":["attachmentId","processId"],"additionalProperties":false}""";

    private static readonly JsonElement EmptyInput = JsonElement.Parse("""{"type":"object","properties":{},"additionalProperties":false}""");
    /// <summary>The arguments <c>puck_exec</c> takes, locally and over HTTP, before each side adds its deadline and
    /// selector.</summary>
    internal static readonly McpInput ExecArguments = new(
        McpParameter.Text(name: "command", description: "Console line or newline-separated script (at most 64 nonblank, noncomment lines).", maxLength: ControlLimits.CommandCharacters, required: true),
        McpParameter.Text(name: "lines", description: "Output filter, applied to each line's answer: one-based line ranges to keep, such as 1-20,40,60-."),
        McpParameter.Text(name: "match", description: "Output filter: keep answer lines containing any of the case-insensitive literal terms separated by |, for example wall|cpu. Regex syntax is unsupported."),
        McpParameter.Shaped(name: "fields", admits: static value => (StringsOf(value: value) is not null),
            schema: """{"type":"array","minItems":1,"items":{"type":"string","minLength":1},"description":"Output filter: keep only these fields, the keys of key=value answers or the property names anywhere in JSON answers."}"""),
        McpParameter.Integer(name: "maxBytes", description: "Output filter: cut each answer to this many UTF-8 bytes, ending in a truncation mark and setting truncated.", maximum: 1_048_576, minimum: 256)
    );
    /// <summary>The arguments <c>puck_capture_frame</c> takes, locally and over HTTP, before each side adds its
    /// deadline and selector.</summary>
    internal static readonly McpInput CaptureArguments = new(
        McpParameter.Integer(name: "tick", description: "settled only: future or current tick to hold and capture after it completes; omitted captures the last completed tick.", maximum: long.MaxValue, minimum: 0),
        McpParameter.Choice(name: "mode", description: "settled holds presentation for a converged still; presented reads live frames as displayed.", values: [ControlCapture.Settled, ControlCapture.Presented], @default: ControlCapture.Settled),
        McpParameter.Integer(name: "frames", description: "presented only: 1 returns the PNG inline; 2..120 writes PNGs and returns a diff report.", maximum: 120, minimum: 1, @default: 1),
        McpParameter.Shaped(name: "region", admits: static value => (RegionOf(value: value) is not null),
            schema: """{"type":"object","description":"presented only: normalized top-left rectangle (0..1) for diff metrics.","properties":{"x":{"type":"number","minimum":0,"maximum":1},"y":{"type":"number","minimum":0,"maximum":1},"width":{"type":"number","exclusiveMinimum":0,"maximum":1},"height":{"type":"number","exclusiveMinimum":0,"maximum":1}},"required":["x","y","width","height"],"additionalProperties":false}""")
    );
    /// <summary>The arguments the remote <c>puck_exec</c> takes, before its attachment id.</summary>
    internal static readonly McpInput RemoteExecArguments = ExecArguments.With(RemoteTimeout);
    /// <summary>The arguments the remote <c>puck_capture_frame</c> takes, before its attachment id.</summary>
    internal static readonly McpInput RemoteCaptureArguments = CaptureArguments.With(RemoteTimeout);
    /// <summary>The arguments the local <c>puck_exec</c> takes.</summary>
    internal static readonly McpInput ExecSelectingWorld = ExecArguments.With(OperationTimeout, Wait, WorldSelector);
    /// <summary>The arguments the local <c>puck_capture_frame</c> takes.</summary>
    internal static readonly McpInput CaptureSelectingWorld = CaptureArguments.With(OperationTimeout, Wait, WorldSelector);
    /// <summary>The arguments <c>puck_wait</c> takes.</summary>
    private static readonly McpInput WaitArguments = WaitInput(relays: false);
    private static readonly McpInput WaitWithRelays = WaitInput(relays: true);
    private static McpInput WaitInput(bool relays) => new McpInput(
        McpParameter.Text(name: "operationId", description: "The operationId a puck_exec, puck_capture_frame, puck_test or puck_world_start answer carries (puck_worlds lists this session's).", required: !relays),
        Wait,
        McpParameter.Flag(name: "cancel", description: "Cancel the operation first, then wait for its end: a start stops any World it launched; a console operation's lines still queued are dropped, its hold ends and its attachment closes, and the answer says what each line came to. Cancelling a relay wait leaves every leg running.")
    ).With(relays ? [McpParameter.Text(name: "relay", description: "Any leg id. Follow all hand-offs until a hold, final turn, lost leg or successor timeout. Give either relay or operationId.")] : []);
    private static readonly JsonElement WorldsOutput = McpOutput.Schema(schema:"""{"type":"object","properties":{"worlds":{"type":"array","items":{"type":"object","properties":{"attachmentId":{"type":"string"},"processId":{"type":"integer"},"document":{"type":"string"},"startedUtc":{"type":"string"},"current":{"type":"boolean","default":false},"started":{"type":"boolean","default":false},"unreachable":{"type":"boolean","default":false,"description":"A running World no call can reach: one this adapter started (started) that answers on no attachment, which puck_world_stop stops, or one built from other sources (reason)."},"reason":{"type":"string","description":"Why an unreachable World cannot be reached, when its attachment says."}},"required":["processId"],"additionalProperties":false}},"operations":{"type":"array","description":"This session's operations: every pending one (start, exec, capture, test or relay), then the few most recently ended. puck_wait answers any of them by operationId.","items":{"type":"object","properties":{"operationId":{"type":"string"},"kind":{"type":"string","enum":["start","exec","capture","test","relay"]},"summary":{"type":"string"},"status":{"type":"string"},"stage":{"type":"string"},"elapsedSeconds":{"type":"integer"},"endedUtc":{"type":"string"},"world":{"type":"object","properties":{"attachmentId":{"type":"string"},"processId":{"type":"integer"}},"required":["processId"]}},"required":["operationId","kind","summary","status","elapsedSeconds"],"additionalProperties":false}},"adapter":{"type":"object","description":"The adapter that answered: its process, the build it runs (moduleId), where that build is installed, and its event log of activations, refused builds, retired workers and prune passes.","properties":{"processId":{"type":"integer"},"moduleId":{"type":"string"},"directory":{"type":"string"},"log":{"type":"string"}},"required":["processId","moduleId","directory"],"additionalProperties":false}},"required":["worlds","operations","adapter"],"additionalProperties":false}""");
    private static readonly JsonElement RunOutput = McpOutput.Schema(schema:$$$$$"""{"type":"object","properties":{"record":{"type":"string","description":"While pending, pass this path to puck mcp wait for one shell wait without a client deadline."},"operationId":{"type":"string","description":"The start's id: puck_wait answers it, puck_world_stop cancels or stops it."},"status":{"type":"string","enum":["pending","started","stopped","refused"]},"output":{"type":"string"},"isError":{"type":"boolean","default":false},"world":{{{{{WorldProperty}}}}},"processId":{"type":"integer"},"stage":{"type":"string","description":"While pending: building (resolving the World build of the checkout's sources), gpu-lease, host-admission (or the phrase naming what holds the start back, such as waiting for the GPU, held by Puck.World 4120) or booting."},"elapsedSeconds":{"type":"integer","description":"While pending: seconds since the start was admitted."},"checkout":{"type":"string"},"build":{"type":"string"},"stateDirectory":{"type":"string"},"stdoutLog":{"type":"string"},"stderrLog":{"type":"string"},"exitCode":{"type":"integer"},"killed":{"type":"boolean","default":false},"leaseReleased":{"type":"boolean","default":false}},"required":["status"],"additionalProperties":false}""");

    // What puck_wait answers: the waited operation's own answer, a start's or a console operation's, so its schema is
    // the members both share, open to the rest.
    private static readonly JsonElement WaitOutput = McpOutput.Schema(schema: """{"type":"object","properties":{"record":{"type":"string","description":"While pending, pass this path to puck mcp wait for one shell wait without a client deadline."},"operationId":{"type":"string"},"status":{"type":"string","enum":["pending","completed","submitted","refused","unknown","started","stopped"]},"kind":{"type":"string"},"stage":{"type":"string"},"elapsedSeconds":{"type":"integer"},"output":{"type":"string"},"isError":{"type":"boolean","default":false},"recalled":{"type":"string"},"closed":{"type":"string"}},"required":["status"]}""");

    /// <summary>The output schema every console-backed tool's structured result satisfies: <c>puck_exec</c> and
    /// <c>puck_capture_frame</c>, locally and over HTTP.</summary>
    internal static readonly JsonElement ResultSchema = McpOutput.Schema(schema:$$$$$"""{"type":"object","properties":{"record":{"type":"string","description":"While pending, pass this path to puck mcp wait for one shell wait without a client deadline."},"operationId":{"type":"string","description":"The operation's id (local Operator): puck_wait answers it, from this call or a later one."},"kind":{"type":"string","description":"While pending: exec or capture."},"stage":{"type":"string","description":"While pending: running, or queued behind the operation ahead of it on its World."},"elapsedSeconds":{"type":"integer","description":"While pending: seconds since the operation was admitted."},"recalled":{"type":"string","description":"Present when the answer was read from the record an earlier or other session left."},"closed":{"type":"string","description":"Why the operation's session closed before its last line, when it did."},"requestId":{"type":"string"},"status":{"type":"string","enum":["completed","submitted","refused","unknown","pending"]},"output":{"type":"string"},"isError":{"type":"boolean","default":false},"clearTranscript":{"type":"boolean","default":false},"truncated":{"type":"boolean","default":false},"world":{{{{{WorldRefProperty}}}}},"data":{"type":["object","array"]},"commands":{"type":"array","items":{"type":"object","properties":{"line":{"type":"integer","description":"One-based line of the submitted script."},"status":{"type":"string","enum":["completed","submitted","refused","unknown"]},"output":{"type":"string"},"clearTranscript":{"type":"boolean","default":false},"truncated":{"type":"boolean","default":false},"data":{"type":["object","array"]}},"required":["line","status"],"additionalProperties":false}}},"required":["status"],"additionalProperties":false}""");

    /// <summary>Runs one tool call on an attachment.</summary>
    /// <param name="client">The attachment the call runs on.</param>
    /// <param name="parameters">The call's name and arguments.</param>
    /// <param name="clock">Drives the call's deadline.</param>
    /// <param name="token">Cancels the call.</param>
    /// <param name="requestId">The control request id for this attachment's next request.</param>
    /// <param name="world">The World the attachment reaches, reported in the result when the call did not name it;
    /// <see langword="null"/> for an attachment that has none to name and for a call that named its World.</param>
    /// <param name="selectsWorld">Whether the call may carry the <c>world</c> selector, which the caller has already
    /// resolved to <paramref name="client"/>; a remote call may not.</param>
    /// <param name="key">The name the World keeps this request's outcome under, or <see langword="null"/>.</param>
    internal static async ValueTask<CallToolResult> CallAsync(IControlSession client, CallToolRequestParams? parameters, TimeProvider clock, CancellationToken token, long requestId = 1, OperatorMcpWorldRef? world = null, bool selectsWorld = false, string? key = null) {
        CallToolResult Fail(string message, bool unknown = true, string? closed = null) => Error(closed: closed, message: message, unknown: unknown, world: world);

        if (
            (parameters is null) ||
            (parameters.Name is not ("puck_exec" or "puck_capture_frame"))
        ) {
            throw new McpProtocolException(
            errorCode: McpErrorCode.InvalidParams,
            message: "Unknown tool."
        );
        }
        var exec = (parameters.Name == "puck_exec");
        // The world selector is read before this call and resolved to `client`; a remote call may not carry one. A local
        // call's deadline is its operation's own; a remote call's is its request's.
        var input = InputOf(tool: parameters.Name, local: selectsWorld);

        if (!input.TryRead(arguments: parameters.Arguments, invalid: out var refused, read: out var read)) {
            return Fail(
                $"Invalid argument: {input.Explain(arguments: parameters.Arguments, invalid: refused, tool: parameters.Name)}",
                unknown: false
            );
        }
        var timeout = (int)(read.Integer(name: "timeoutMs") ?? (selectsWorld ? Timeout.Infinite : 30_000));
        var command = read.Text(name: "command");
        var mode = read.Text(name: "mode");
        var frames = (int?)read.Integer(name: "frames");
        var region = ((read.Value(name: "region") is { } regionValue) ? RegionOf(value: regionValue) : null);
        var tick = (ulong?)read.Integer(name: "tick");
        var filter = FilterOf(read: read, refusal: out var invalid);

        if (invalid is not null) {
            return Fail(
                $"Invalid argument: {invalid}.",
                unknown: false
            );
        }
        var captureOptions = (((mode ?? (((frames is not null) || (region is not null)) ? ControlCapture.Presented : ((tick is not null) ? ControlCapture.Settled : null))) is { } named)
            ? new ControlCapture(Frames: (frames ?? 1), Mode: named, Region: region, Tick: tick)
            : null);

        if (LocalControlServer.Validate(request: new(
            Capture: captureOptions,
            Command: command,
            Id: 1,
            Key: key,
            Operation: (exec
            ? "exec"
            : "capture"),
            TimeoutMilliseconds: timeout
        )) is { } refusal) {
            return Fail(
            refusal.Output,
            unknown: false
        );
        }
        try {
            var request = new ControlRequest(
                Capture: captureOptions,
                Command: command,
                Id: requestId,
                Key: key,
                Operation: (exec
                ? "exec"
                : "capture"),
                TimeoutMilliseconds: timeout
            );
            using var deadline = new OperationDeadline(
                caller: token,
                timeout: TimeSpan.FromMilliseconds(value: timeout),
                timeProvider: clock
            );

            var operation = client.ExecuteAsync(
                request,
                deadline.Token
            );
            // A host can ignore cancellation. Bound the caller and observe a late failure without replaying work.
            operation.Observe();
            // An in-process session's long output is cut to the transport limit as the control server cuts it, its
            // status kept.
            var result = (await operation.WaitAsync(cancellationToken: deadline.Token).ConfigureAwait(continueOnCapturedContext: false))?.Bounded();

            if (
                (result is null) ||
                ((client is not LocalControlClient) && !result.IsValidFor(request: request))
            ) { client.Dispose(); return Fail("Host returned an invalid result; inspect state before retrying."); }
            return Answer(filter: filter, response: result, world: world);
        } catch (Exception error) when (((error is TimeoutException) || ((error is OperationCanceledException) && !token.IsCancellationRequested))) {
            client.Dispose();
            return Fail($"The operation's own {timeout}-millisecond deadline passed with work still running, so its attachment was closed and the outcome is unknown. {Inspect(client: client)}",
                closed: $"its own {timeout}-millisecond deadline passed with work still running");
        } catch (OperationCanceledException) {
            client.Dispose();
            throw;
        } catch (Exception error) when ((error is IOException or InvalidDataException or System.Net.Sockets.SocketException or ObjectDisposedException or JsonException)) {
            return Fail($"The attachment closed during the call ({error.Message.TrimEnd('.')}); the outcome may be unknown. {Inspect(client: client)}",
                closed: $"its attachment closed ({error.Message.TrimEnd('.')})");
        }
    }
    // The output filter a console call asks for, or null with why its arguments make none.
    private static ConsoleOutputFilter? FilterOf(McpArguments read, out string? refusal) => ConsoleOutputFilter.Create(
        fields: ((read.Value(name: "fields") is { } fields) ? StringsOf(value: fields) : null),
        lines: read.Text(name: "lines"),
        match: read.Text(name: "match"),
        maxBytes: (int?)read.Integer(name: "maxBytes"),
        refusal: out refusal
    );
    /// <summary>Shapes a World's response as the tool's answer.</summary>
    /// <param name="response">What the World answered.</param>
    /// <param name="filter">The output filter the call asked for, or <see langword="null"/>.</param>
    /// <param name="world">The World to name, for a call that named none.</param>
    /// <param name="closed">Why the operation's session closed before its last line, when it did.</param>
    /// <returns>The answer.</returns>
    internal static CallToolResult Answer(ControlResponse response, ConsoleOutputFilter? filter = null, OperatorMcpWorldRef? world = null, string? closed = null) {
        if (filter is { Active: true }) { response = filter.Apply(response: response); }

        return Result(
            ((response.Id == 0)
            ? null
            : response.Id.ToString(provider: CultureInfo.InvariantCulture)),
            response.Status,
            response.Output,
            response.IsError,
            response.ClearTranscript,
            response.Png,
            response.Truncated,
            world,
            response.Commands,
            closed
        );
    }
    /// <summary>The arguments a console-backed tool takes on a side.</summary>
    /// <param name="tool"><c>puck_exec</c> or <c>puck_capture_frame</c>.</param>
    /// <param name="local">Whether the call is the local Operator's, which names its World and waits by window.</param>
    /// <returns>The arguments.</returns>
    internal static McpInput InputOf(string tool, bool local) => ((tool == "puck_exec")
        ? (local ? ExecSelectingWorld : RemoteExecArguments)
        : (local ? CaptureSelectingWorld : RemoteCaptureArguments));
    // What an unknown outcome names for the caller to do before any retry. The local adapter has already asked the World
    // (OperatorOperations) when a caller reads this, so it stands only when the World could not answer.
    private static string Inspect(IControlSession client) {
        var world = ((client is LocalControlClient { Endpoint: var endpoint }) ? $"World {endpoint.ProcessId}" : "the World");

        return $"Before retrying, check that puck_worlds still lists {world} (if not, it exited: puck_wait on its start or its stderrLog says why), " +
            "read its `host.log last 20` for the command's echo or refusal, and read the state the command changes. A local operation's puck_wait asks the World again; the next call attaches anew.";
    }
    /// <summary>Describes a World's attachment file for a result.</summary>
    /// <param name="info">What the World published.</param>
    /// <returns>The World as a result's <c>world</c> member and a listing entry carry it.</returns>
    internal static OperatorMcpWorld Describe(LocalEndpointInfo info) => new(
        AttachmentId: info.Id,
        Document: info.World,
        ProcessId: info.ProcessId,
        StartedUtc: info.StartedUtc
    );
    /// <summary>Names a World's attachment file by the two ids a call can address it with.</summary>
    /// <param name="info">What the World published.</param>
    /// <returns>The World as a console-backed result's <c>world</c> member carries it.</returns>
    internal static OperatorMcpWorldRef Reference(LocalEndpointInfo info) => new(
        AttachmentId: info.Id,
        ProcessId: info.ProcessId
    );
    internal static Tool WorldsTool() => new() {
        Name = "puck_worlds",
        Title = "List Worlds and pending starts",
        Description = "Activated builds take effect on the next call. " + Ownership + "Use attachmentId or processId as world in every console or capture call. This lists each running World that accepts an Operator attachment (attachmentId, processId, document, startedUtc, current for the default target when world is omitted, started for one this adapter started and puck_world_stop stops), each World no call can reach (unreachable: one it started that answers on no attachment, or one built from other sources, with the reason), the session's operations (every pending start, exec, capture, test run or relay wait with its stage, then the most recently ended, each with the operationId puck_wait answers), and the adapter build serving it with that adapter's event log.",
        InputSchema = EmptyInput,
        OutputSchema = WorldsOutput,
        Annotations = new() { DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false, ReadOnlyHint = true },
    };
    internal static Tool StartTool() => new() {
        Name = "puck_world_start",
        Title = "Start a World",
        Description = "Start a World from a checkout's current src/Puck.World Release build and answer once it accepts an attachment (started, with its processId and attachmentId) or once this call's wait ends first (pending, with operationId and the stage: building, gpu-lease, host-admission or booting); the start continues either way, so wait on it with puck_wait and never repeat the start. Stop a started World with puck_world_stop. Boots headless with --devices none, its own state directory and --control unless windowed or ownerPlay is set; a windowed World holds the GPU lease until exit. pins restores the operator pins a puck_world_stop with pins saved for the same document. environment passes driver and profiler variables (RADV_, ACO_, MESA_, VK_, AMD_ prefixes only) to the World, such as a RADV thread trace's. Session exit cancels pending starts and stops its Worlds. " + Ownership,
        InputSchema = OperatorWorlds.StartArguments.Schema,
        OutputSchema = RunOutput,
        Annotations = new() { DestructiveHint = false, IdempotentHint = false, OpenWorldHint = true, ReadOnlyHint = false },
    };
    internal static Tool WaitTool(bool relays) => new() {
        Name = "puck_wait",
        Title = "Wait for an operation",
        Description = Ownership + (relays ? "Follow an entire coding relay with relay set to any leg id. Returns relay.reason, relay.legs, relay.state and relay.exitCode. For a pending wait resume by operationId. " : string.Empty) + "Wait for an operation (a puck_world_start, puck_exec, puck_capture_frame or puck_test answer's operationId) to end and answer its outcome the moment it does, in the shape its own tool answers: a started World, a script's lines, a still. The wait lasts just under as long as this client waits for a tool call unless waitMs says otherwise; if the operation is still running then, the answer is pending with its stage, and the same call again keeps waiting. An ended operation's answer repeats, from this session or a later one (an earlier session's operations answer from the record it left). cancel ends the operation first. To wait for a condition in a World, run world.wait in puck_exec (world.wait bakes, world.wait residency, world.wait ready, world.wait until <tick>): with no seconds it holds until the condition holds.",
        InputSchema = (relays ? WaitWithRelays : WaitArguments).Schema,
        OutputSchema = WaitOutput,
        Annotations = new() { DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false, ReadOnlyHint = false },
    };
    internal static Tool StopTool() => new() {
        Name = "puck_world_stop",
        Title = "Stop a World or pending start",
        Description = Ownership + "Stop a World this session started with puck_world_start, named by world or by its start's operationId: with pins, first save its operator pins (world.pins save) for the next start with pins; then send quit, kill its process tree after timeoutMs, release its GPU lease, and return exitCode and log paths. A start still pending is cancelled, stopping any World it launched. Foreign Worlds are refused and untouched. After an unknown outcome, check puck_worlds before retrying.",
        InputSchema = OperatorWorlds.StopArguments.Schema,
        OutputSchema = RunOutput,
        Annotations = new() { DestructiveHint = true, IdempotentHint = false, OpenWorldHint = false, ReadOnlyHint = false },
    };

    /// <summary>The arguments <c>puck_compile</c> takes.</summary>
    internal static readonly McpInput CompileArguments = new(
        McpParameter.Text(name: "source", description: "The world .puck source to check: relative to the adapter's checkout, or an absolute path (a worktree's source included).", required: true),
        McpParameter.Flag(name: "validate", description: "Compose and validate every root the source emits, as puck compile does; false only lowers it.", @default: true)
    );
    private static readonly JsonElement CompileOutput = McpOutput.Schema(schema:"""{"type":"object","properties":{"success":{"type":"boolean"},"refusal":{"type":"string"},"documents":{"type":"array","items":{"type":"string"}},"evaluationWork":{"type":"integer"},"elapsedMilliseconds":{"type":"integer"},"allocatedBytes":{"type":"integer"},"heldBytes":{"type":"integer","description":"What the adapter process holds live after the check and a compacting collection: the warm session's cost."},"diagnostics":{"type":"array","items":{"type":"object","properties":{"code":{"type":"string"},"severity":{"type":"string","enum":["error","warning","info"]},"message":{"type":"string"},"path":{"type":"string"},"line":{"type":"integer"},"column":{"type":"integer"}},"required":["code","severity","message","line","column"],"additionalProperties":false}}},"required":["success","documents","evaluationWork","elapsedMilliseconds","allocatedBytes","heldBytes","diagnostics"],"additionalProperties":false}""");
    // One check at a time: the compile session a check reaches is the process's one, and a check is CPU work a second
    // would only slow.
    private static readonly SemaphoreSlim CompileGate = new(initialCount: 1, maxCount: 1);

    internal static Tool CompileTool() => new() {
        Name = "puck_compile",
        Title = "Check a Puck source",
        Description = "Check a world .puck source with the adapter checkout's compiler (a worktree whose compiler code changed checks with its own CLI) as puck compile does, but writing nothing: compile it, compose and validate every root it emits, and answer structured diagnostics (code, severity, message, path, line, column), the documents it emits, its evaluation work, the call's time and allocation, and what the warm session holds. The compile session stays warm for the adapter's life, so a source checked again reuses every parse, composition and evaluation that still stands; prefer it to a puck compile process after an edit.",
        InputSchema = CompileArguments.Schema,
        OutputSchema = CompileOutput,
        Annotations = new() { DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false, ReadOnlyHint = true },
    };
    // Runs one check through the checkout's compiler on a pool thread, timed and with its allocation counted, and answers
    // every finding with a one-line summary.
    private static async Task<CallToolResult> CompileAsync(IDictionary<string, JsonElement>? arguments, OperatorLanguage language, CancellationToken cancellationToken) {
        if (!CompileArguments.TryRead(arguments: arguments, invalid: out var refused, read: out var read)) {
            return Refused(message: $"Invalid argument: {CompileArguments.Explain(arguments: arguments, invalid: refused, tool: "puck_compile")}");
        }
        var source = read.Text(name: "source")!;
        var validate = read.Flag(name: "validate", @default: true);

        await CompileGate.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        try {
            var allocated = GC.GetTotalAllocatedBytes(precise: false);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var answer = await Task.Run(function: () => language.Check(arg1: source, arg2: validate), cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
            var elapsed = clock.ElapsedMilliseconds;
            var bytes = Math.Max(val1: 0L, val2: (GC.GetTotalAllocatedBytes(precise: false) - allocated));
            // The adapter lives beside the Worlds it starts and shares their machine's memory: a check's garbage (gigabytes
            // for a large root) is returned to the operating system before the answer, and what stays is the warm session
            // alone, reported so its cost is seen.
            GC.Collect(generation: GC.MaxGeneration, mode: GCCollectionMode.Aggressive, blocking: true, compacting: true);
            var held = GC.GetTotalMemory(forceFullCollection: false);
            var diagnostics = new System.Text.Json.Nodes.JsonArray();

            foreach (var finding in answer.Diagnostics) {
                var entry = new System.Text.Json.Nodes.JsonObject { ["code"] = finding.Code, ["severity"] = finding.Severity, ["message"] = finding.Message };

                if (finding.Path is { } path) { entry["path"] = path; }
                entry["line"] = finding.Line;
                entry["column"] = finding.Column;
                diagnostics.Add(item: entry);
            }
            var data = new System.Text.Json.Nodes.JsonObject {
                ["success"] = answer.Success,
                ["documents"] = new System.Text.Json.Nodes.JsonArray([.. answer.Documents.Select(selector: static name => (System.Text.Json.Nodes.JsonNode?)name)]),
                ["evaluationWork"] = answer.EvaluationWork,
                ["elapsedMilliseconds"] = elapsed,
                ["allocatedBytes"] = bytes,
                ["heldBytes"] = held,
                ["diagnostics"] = diagnostics,
            };

            if (answer.Refusal is { } refusal) { data["refusal"] = refusal; }

            var errors = answer.Diagnostics.Count(predicate: static finding => (finding.Severity == "error"));
            var warnings = answer.Diagnostics.Count(predicate: static finding => (finding.Severity == "warning"));
            var summary = ((answer.Refusal is { } reason)
                ? $"{source}: not checked: {reason}"
                : $"{source}: {(answer.Success ? (validate ? "validated" : "compiled") : "failed")}, {errors} error(s), {warnings} warning(s).");

            return new() { Content = [new TextContentBlock { Text = summary }], IsError = (answer.Refusal is not null), StructuredContent = JsonElement.Parse(json: data.ToJsonString()) };
        } finally {
            CompileGate.Release();
        }
    }

    /// <summary>The arguments <c>puck_library</c> takes.</summary>
    internal static readonly McpInput LibraryArguments = new(
        McpParameter.Text(name: "query", description: "Words a declaration's name, comment or source path holds, such as 'camera move' or 'timer'; every word must match, ignoring case.", required: true),
        McpParameter.Integer(name: "limit", description: "The most declarations answered.", maximum: 200, minimum: 1, @default: 20)
    );
    private static readonly JsonElement LibraryOutput = McpOutput.Schema(schema: """{"type":"object","properties":{"searched":{"type":"integer","description":"How many declarations the standard library holds."},"matches":{"type":"array","items":{"type":"object","properties":{"kind":{"type":"string","enum":["template","function","let"]},"signature":{"type":"string"},"summary":{"type":"string"},"path":{"type":"string"},"line":{"type":"integer"}},"required":["kind","signature","summary","path","line"],"additionalProperties":false}}},"required":["searched","matches"],"additionalProperties":false}""");

    internal static Tool LibraryTool() => new() {
        Name = "puck_library",
        Title = "Search the standard library",
        Description = "Find what the standard library (worlds/standard) offers by what it is called or what its comment says it does: each template, function or value with its signature and parameter defaults, the comment above it, and where it stands, best first. The same search as `puck library <terms>`; docs/reference/standard-library.md lists every declaration.",
        InputSchema = LibraryArguments.Schema,
        OutputSchema = LibraryOutput,
        Annotations = new() { DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false, ReadOnlyHint = true },
    };
    // Runs one library search on a pool thread and answers every match and a count.
    private static async Task<CallToolResult> LibraryAsync(IDictionary<string, JsonElement>? arguments, OperatorLanguage language, CancellationToken cancellationToken) {
        if (!LibraryArguments.TryRead(arguments: arguments, invalid: out var refused, read: out var read)) {
            return Refused(message: $"Invalid argument: {LibraryArguments.Explain(arguments: arguments, invalid: refused, tool: "puck_library")}");
        }
        var query = read.Text(name: "query")!;
        var limit = (int)(read.Integer(name: "limit") ?? 20);
        var answer = await Task.Run(function: () => language.Search(arg1: query, arg2: limit), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        var matches = new System.Text.Json.Nodes.JsonArray();

        foreach (var match in answer.Matches) {
            matches.Add(item: new System.Text.Json.Nodes.JsonObject { ["kind"] = match.Kind, ["signature"] = match.Signature, ["summary"] = match.Summary, ["path"] = match.Path, ["line"] = match.Line });
        }
        return new() {
            Content = [new TextContentBlock { Text = $"{answer.Matches.Count} of {answer.Searched} declarations match '{query}'." }],
            IsError = (answer.Unparsed.Count > 0),
            StructuredContent = JsonElement.Parse(json: new System.Text.Json.Nodes.JsonObject { ["searched"] = answer.Searched, ["matches"] = matches, ["unparsed"] = new System.Text.Json.Nodes.JsonArray([.. answer.Unparsed.Select(selector: static path => (System.Text.Json.Nodes.JsonNode?)path)]) }.ToJsonString()),
        };
    }

    /// <summary>The arguments <c>puck_test</c> takes.</summary>
    internal static readonly McpInput TestArguments = new(
        McpParameter.Text(name: "source", description: "What puck test proves: a .puck source with test blocks, a canary directory, a <stem>.disclosure.json fixture, or a directory holding them, relative to the adapter's checkout or a full path inside it.", required: true),
        McpParameter.Shaped(name: "filter", admits: static value => (StringsOf(value: value) is not null),
            schema: """{"type":"array","minItems":1,"items":{"type":"string","minLength":1},"description":"Globs over test world names, canary ids and fixture names, as puck test --filter takes them; a proof runs when any matches."}"""),
        McpParameter.Flag(name: "reproduce", description: "Also replay each authority's recorded input from its checkpoint and require the same hashes, as puck test --reproduce does."),
        McpParameter.Integer(name: "jobs", description: "The most World processes run at once (puck test --jobs).", maximum: 8, minimum: 1, @default: 1),
        Wait
    );
    private static readonly SemaphoreSlim TestGate = new(initialCount: 1, maxCount: 1);
    private static readonly JsonElement TestOutput = McpOutput.Schema(schema: """{"type":"object","properties":{"status":{"type":"string","enum":["completed","refused","pending"]},"operationId":{"type":"string","description":"The run's id: puck_wait answers it, from this call or a later one."},"record":{"type":"string","description":"While pending, pass this path to puck mcp wait for one shell wait without a client deadline."},"kind":{"type":"string"},"stage":{"type":"string","description":"While pending: running, or queued behind another run."},"elapsedSeconds":{"type":"integer"},"exitCode":{"type":"integer","description":"0 pass, 1 fail, 2 refused."},"verdict":{"type":"string","enum":["pass","fail","refused"]},"elapsedMilliseconds":{"type":"number"},"transcript":{"type":"string"},"refusal":{"type":["string","null"]},"output":{"type":"string"},"isError":{"type":"boolean","default":false}},"required":["status"],"additionalProperties":false}""");

    internal static Tool TestTool() => new() {
        Name = "puck_test",
        Title = "Run World tests",
        Description = "Run a world's test blocks (given/when/expect), a canary proof or a disclosure fixture as puck test does, on fresh workers for each run, without a puck process of its own. Answers the verdict and the verb's transcript, or pending with operationId once this call's wait ends first; the run continues, and puck_wait answers it the moment it ends. One test run at a time; it builds the checkout's World first when its sources changed. A directory runs the test worlds under it inside this checkout, never inside a nested worktree.",
        InputSchema = TestArguments.Schema,
        OutputSchema = TestOutput,
        Annotations = new() { DestructiveHint = false, IdempotentHint = false, OpenWorldHint = true, ReadOnlyHint = false },
    };
    // Admits one test run as an operation and waits for its verdict as long as the window allows.
    private static async Task<CallToolResult> TestAsync(IDictionary<string, JsonElement>? arguments, OperatorLanguage language, OperatorOperations operations, TimeSpan window, CancellationToken cancellationToken) {
        if (!TestArguments.TryRead(arguments: arguments, invalid: out var refused, read: out var read)) {
            return Refused(message: $"Invalid argument: {TestArguments.Explain(arguments: arguments, invalid: refused, tool: "puck_test")}");
        }
        var request = new OperatorTestRequest(
            Filters: ((read.Value(name: "filter") is { } filter) ? (StringsOf(value: filter) ?? []) : []),
            Jobs: (int)(read.Integer(name: "jobs") ?? 1),
            Reproduce: read.Flag(name: "reproduce"),
            Source: read.Text(name: "source")!);
        var operation = operations.Admit(
            inline: true,
            kind: "test",
            run: (operation, stop) => RunTestAsync(language: language, operation: operation, request: request, stop: stop),
            summary: request.Source
        );

        return await operations.AwaitAsync(cancellationToken: cancellationToken, operation: operation, window: window).ConfigureAwait(continueOnCapturedContext: false);
    }
    // Runs one test request on a pool thread, one at a time, and answers its verdict and transcript. The verb cannot be
    // interrupted, so a cancelled run answers at once and keeps its turn until the verb returns.
    private static async Task<CallToolResult> RunTestAsync(OperatorOperation operation, OperatorTestRequest request, OperatorLanguage language, CancellationToken stop) {
        if (!await TestGate.WaitAsync(millisecondsTimeout: 0, cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false)) {
            operation.Stage = "queued behind another test run";
            await TestGate.WaitAsync(cancellationToken: stop).ConfigureAwait(continueOnCapturedContext: false);
        }
        operation.Stage = "running";
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var run = Task.Run(function: () => {
            try { return language.Test(arg: request); } finally { TestGate.Release(); }
        }, cancellationToken: CancellationToken.None);

        run.Observe();
        var answer = await run.WaitAsync(cancellationToken: stop).ConfigureAwait(continueOnCapturedContext: false);
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(startingTimestamp: started).TotalMilliseconds;
        var verdict = answer.ExitCode switch { 0 => "pass", 1 => "fail", _ => "refused" };
        var text = ((answer.Refusal is { } refusal) ? $"puck_test refused: {refusal}" : $"puck_test: {verdict} in {(elapsed / 1000.0).ToString(format: "F1", provider: System.Globalization.CultureInfo.InvariantCulture)} s.");

        // A failing proof is an answer; a run the verb refused (exit 2) proved nothing, which is the call's error.
        return new() {
            Content = [new TextContentBlock { Text = text }],
            IsError = (verdict == "refused"),
            StructuredContent = JsonElement.Parse(json: new System.Text.Json.Nodes.JsonObject {
                ["status"] = ((verdict == "refused") ? "refused" : "completed"),
                ["exitCode"] = answer.ExitCode,
                ["verdict"] = verdict,
                ["elapsedMilliseconds"] = elapsed,
                ["transcript"] = answer.Transcript,
                ["refusal"] = answer.Refusal,
            }.ToJsonString()),
        };
    }

    // A JSON array literal of the strings, for a schema's enum.
    internal static string JsonStrings(IReadOnlyList<string> values) => new JsonArray([.. values.Select(selector: static value => ((JsonNode?)JsonValue.Create(value: value)))]).ToJsonString();
    // The strings of a nonempty array of strings, or null for any other value.
    internal static string[]? StringsOf(JsonElement value) {
        if ((value.ValueKind != JsonValueKind.Array) || (value.GetArrayLength() == 0) || value.EnumerateArray().Any(predicate: static item => (item.ValueKind != JsonValueKind.String))) { return null; }

        return [.. value.EnumerateArray().Select(selector: static item => item.GetString()!)];
    }
    // The region argument's x, y, width and height, or null when it is not an object of four numbers; the control
    // request's validation judges the values.
    private static double[]? RegionOf(JsonElement value) {
        if (
            (value.ValueKind != JsonValueKind.Object) ||
            !value.TryGetProperty(propertyName: "x", value: out var x) || (x.ValueKind != JsonValueKind.Number) ||
            !value.TryGetProperty(propertyName: "y", value: out var y) || (y.ValueKind != JsonValueKind.Number) ||
            !value.TryGetProperty(propertyName: "width", value: out var width) || (width.ValueKind != JsonValueKind.Number) ||
            !value.TryGetProperty(propertyName: "height", value: out var height) || (height.ValueKind != JsonValueKind.Number) ||
            (value.EnumerateObject().Count() != 4)
        ) {
            return null;
        }

        return [x.GetDouble(), y.GetDouble(), width.GetDouble(), height.GetDouble()];
    }

    /// <summary>Returns the <c>puck_capture_frame</c> tool over <paramref name="input"/>, its arguments plus whatever
    /// selector the serving side adds.</summary>
    /// <param name="input">The arguments the tool advertises; <see langword="null"/> is <see cref="CaptureArguments"/>.</param>
    /// <returns>The tool.</returns>
    internal static Tool CaptureTool(McpInput? input = null) => new() {
        Name = "puck_capture_frame",
        Title = "Capture World frames",
        Description = ((input is null) ? string.Empty : (WorldTarget + Waiting)) + "Capture the composed frame (with overlays, up to 16 MiB PNG) ordered after prior commands on this attachment. mode settled (default) holds simulation and presentation after the target tick so temporal views converge into a clean still (reporting tick=<T> hash=<state> pose=<pose> in output), hiding frame-to-frame defects. mode presented captures live display output without holding: frames=1 returns the PNG inline; frames=2..120 writes PNGs on the host and returns a per-frame diff and luma report (with presentation indices, ticks, and optional region) to diagnose flicker, ghosting, or trails. External desktop/camera screens show capture fill while armed; see help world.screenshot and help world.lockstep.",
        InputSchema = (input ?? CaptureArguments).Schema,
        OutputSchema = ResultSchema,
        Annotations = new() { DestructiveHint = false, IdempotentHint = false, OpenWorldHint = false, ReadOnlyHint = false },
    };
    // A call a tool with its own output schema could not run: the reason alone, with no structured content to break that
    // schema.
    internal static CallToolResult Refused(string message) => new() { Content = [new TextContentBlock { Text = message }], IsError = true };
    internal static CallToolResult Error(string message, bool unknown = true, OperatorMcpWorldRef? world = null, string? closed = null) => Result(
        clearTranscript: false,
        closed: closed,
        isError: true,
        output: message,
        png: null,
        requestId: null,
        status: (unknown
        ? "unknown"
        : "refused"),
        truncated: false,
        world: world
    );
    /// <summary>Returns the <c>puck_exec</c> tool over <paramref name="input"/>, its arguments plus whatever selector
    /// the serving side adds.</summary>
    /// <param name="input">The arguments the tool advertises; <see langword="null"/> is <see cref="ExecArguments"/>.</param>
    /// <returns>The tool.</returns>
    internal static Tool ExecTool(McpInput? input = null) => new() {
        Name = "puck_exec",
        Title = "Run World console commands",
        Description = (WorldTarget + "Execute a Puck console line or newline-separated script (up to 64 nonblank, noncomment lines and 8192 characters) as the local Operator. Lines queue together on one session and settle in order, so successive simulation commands apply on adjacent ticks and world.wait holds only this script; scripts continue after refusals and report per-line results in commands. " + Waiting + "Use help (--names, --full, or <prefix>), help world.at, and help world.screenshot to discover commands. Read the World log with host.log (filters match, last, category, ticks). world.reload reports stage costs and work counters. A large answer (world.affordances, world.grants) is narrowed, never changing what the command does, by lines (ranges such as 1-20,40), match (case-insensitive literal text with | between alternatives, for example wall|cpu), fields (keys of key=value answers or JSON properties) and maxBytes (a cut with an explicit mark); each applies to every line's answer. " + StatusMeanings),
        InputSchema = (input ?? ExecArguments).Schema,
        OutputSchema = ResultSchema,
        Annotations = new() { DestructiveHint = true, IdempotentHint = false, OpenWorldHint = true, ReadOnlyHint = false },
    };

    private static CallToolResult ListWorlds(IDictionary<string, JsonElement>? arguments, OperatorAttachment attachment, OperatorWorlds worlds, OperatorOperations operations) {
        if (arguments is { Count: > 0 }) {
            return Refused(message: $"Invalid argument: {arguments.Keys.First()}. puck_worlds takes no arguments.");
        }

        // The operations are read before the Worlds, so a start finishing between the reads is listed as one or the
        // other, or both, never neither.
        var listedOperations = operations.Listed();
        var owned = worlds.Owned();
        var reachable = attachment.List();
        var answering = reachable.Select(selector: static entry => entry.Info.ProcessId).ToHashSet();
        var listed = new OperatorMcpWorldList(
            Adapter: new OperatorMcpAdapter(
                Directory: PuckPaths.Slashed(path: AppContext.BaseDirectory),
                Log: ((AdapterLog.Path is { } log) ? PuckPaths.Slashed(path: log) : null),
                ModuleId: typeof(OperatorMcpServer).Module.ModuleVersionId.ToString(),
                ProcessId: Environment.ProcessId
            ),
            Operations: listedOperations,
            Worlds: [
                .. reachable.Select(selector: entry => new OperatorMcpListedWorld(AttachmentId: entry.Info.Id, Current: entry.Current, Document: entry.Info.World,
                    ProcessId: entry.Info.ProcessId, Started: worlds.Owns(processId: entry.Info.ProcessId), StartedUtc: entry.Info.StartedUtc, Unreachable: false)),
                .. owned.Where(predicate: world => !answering.Contains(item: world.ProcessId)).Select(selector: static world => new OperatorMcpListedWorld(
                    AttachmentId: world.AttachmentId, Current: false, Document: PuckPaths.Slashed(path: world.Document), ProcessId: world.ProcessId, Started: true, StartedUtc: null, Unreachable: true)),
                .. attachment.Foreign().Select(selector: entry => new OperatorMcpListedWorld(AttachmentId: entry.Info.Id, Current: false, Document: entry.Info.World,
                    ProcessId: entry.Info.ProcessId, Reason: entry.Why, Started: worlds.Owns(processId: entry.Info.ProcessId), StartedUtc: entry.Info.StartedUtc, Unreachable: true)),
            ]
        );
        var data = JsonSerializer.SerializeToElement(listed, OperatorMcpJson.Default.OperatorMcpWorldList);

        // A listing is data alone, so its text is the same JSON for a client that reads only text.
        return new() { Content = [new TextContentBlock { Text = data.GetRawText() }], IsError = false, StructuredContent = data };
    }
    private static JsonElement? DataOf(string output, bool truncated) {
        if (truncated || (output.AsSpan().TrimStart() is not [('{' or '['), ..])) { return null; }
        try {
            using var json = JsonDocument.Parse(output);

            return json.RootElement.Clone();
        } catch (JsonException) { return null; }
    }
    // The longest refused line's output a script's status text quotes.
    private const int RefusalQuoteCharacters = 160;
    // The most refused lines a script's status text quotes.
    private const int RefusalQuoteLines = 5;

    // What a client that shows only the text of a result reads: the status, and for a script that ran, which lines were
    // refused and why, since the per-line answers travel in the structured content.
    private static string ScriptText(string status, ControlCommandResult[] commands) {
        var refused = commands.Where(predicate: static line => (line.Status == "refused")).ToArray();
        var unsettled = commands.Count(predicate: static line => (line.Status == "unknown"));
        var ran = $"{status} {commands.Length} lines{((unsettled > 0) ? $", {unsettled} not settled yet" : string.Empty)}";

        if (refused.Length == 0) {
            return ran;
        }

        var quoted = string.Join(
            separator: "; ",
            values: refused.Take(count: RefusalQuoteLines).Select(selector: static line => {
                var output = line.Output.ReplaceLineEndings(replacementText: " ");

                return $"line {line.Line}: {((output.Length > RefusalQuoteCharacters) ? output[..RefusalQuoteCharacters] + "..." : output)}";
            })
        );

        return $"{ran}, {refused.Length} refused ({quoted}{((refused.Length > RefusalQuoteLines) ? "; ..." : string.Empty)}); every line's answer is in the structured commands";
    }
    private static CallToolResult Result(string? requestId, string status, string output, bool isError, bool clearTranscript, byte[]? png, bool truncated, OperatorMcpWorldRef? world = null, ControlCommandResult[]? commands = null, string? closed = null) {
        var single = (commands is null);
        var data = (single ? DataOf(output: output, truncated: truncated) : null);
        var metadata = JsonSerializer.SerializeToElement(
            new OperatorMcpResultMetadata(
                ClearTranscript: clearTranscript,
                Closed: closed,
                IsError: isError,
                Output: ((single && (data is null) && !string.IsNullOrEmpty(value: output)) ? output : null),
                RequestId: requestId,
                Status: status,
                Truncated: truncated,
                World: world,
                Data: data,
                Commands: commands?.Select(selector: static line => {
                    var lineData = DataOf(output: line.Output, truncated: line.Truncated);

                    return new OperatorMcpCommandResult(
                        line.Line,
                        line.Status,
                        (((lineData is null) && !string.IsNullOrEmpty(value: line.Output)) ? line.Output : null),
                        line.ClearTranscript,
                        line.Truncated,
                        lineData
                    );
                }).ToArray()
            ),
            OperatorMcpJson.Default.OperatorMcpResultMetadata
        );
        // A script that ran is a completed call whose lines carry their own verdicts: flagging the call as an error
        // would make a client show only the text and drop every line's answer.
        var failed = (isError && single);
        List<ContentBlock> content = [new TextContentBlock {
            Text = (single
                ? ((isError && !string.IsNullOrEmpty(value: output)) ? output : status)
                : ScriptText(status: status, commands: commands!)),
        }];

        if (
            !isError &&
            (png is { Length: > 0 })
        ) {
            content.Add(item: ImageContentBlock.FromBytes(
            bytes: png,
            mimeType: "image/png"
        ));
        }
        return new() { Content = content, IsError = failed, StructuredContent = metadata };
    }

    // Report at the client-facing endpoint every five seconds while a call that waits is open: a client that resets an
    // idle limit on progress (Claude Code's) keeps the call however long it waits. A front forwards no progress token to
    // its worker, so each request has just one reporter, even when routed to the worker that admitted its operation.
    internal static McpRequestFilter<CallToolRequestParams, CallToolResult> Progress(TimeProvider clock) => next => async (context, token) => {
        if ((context.Params is not { ProgressToken: { } progressToken } request) || !OperatorCallWindow.Waits(tool: request.Name)) {
            return await next(context, token).ConfigureAwait(continueOnCapturedContext: false);
        }

        var begun = clock.GetTimestamp();
        using var timer = new PeriodicTimer(period: TimeSpan.FromSeconds(seconds: 5), timeProvider: clock);
        async Task ReportAsync() {
            while (await timer.WaitForNextTickAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false)) {
                var elapsed = clock.GetElapsedTime(startingTimestamp: begun).TotalSeconds;

                await context.Server.NotifyProgressAsync(progressToken: progressToken, progress: new ProgressNotificationValue {
                    Progress = (float)elapsed, Message = $"{request.Name} pending for {elapsed:0} s",
                }, cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
            }
        }
        var reporting = ReportAsync();

        try {
            return await next(context, token).ConfigureAwait(continueOnCapturedContext: false);
        } finally {
            timer.Dispose();
            await reporting.ConfigureAwait(continueOnCapturedContext: false);
        }
    };

    // Some local clients expose only text, others only structured content. Mirror the final object after
    // dispatch (including a completed start's startId), without changing a cached reply or a remote call.
    private static CallToolResult WithJsonText(CallToolResult result) {
        if (result.StructuredContent is not { } data) { return result; }
        var json = data.GetRawText();
        var text = result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text;
        if (text == json) { return result; }
        var end = text?.AsSpan().IndexOfAny('\r', '\n') ?? -1;
        var summary = ((end < 0) ? text : text![..end]);

        return new CallToolResult {
            Content = [new TextContentBlock { Text = (string.IsNullOrEmpty(summary) ? json : $"{summary}\n{json}") },
                .. result.Content.Where(predicate: static block => block is not TextContentBlock)],
            IsError = result.IsError,
            StructuredContent = data,
            Meta = result.Meta,
        };
    }

    // The tools a local adapter offers, in the order a client lists them.
    private static Tool[] Tools(bool language, OperatorAgents? agents) => [WorldsTool(), StartTool(), WaitTool(relays: (agents is not null)), StopTool(), ExecTool(input: ExecSelectingWorld), CaptureTool(input: CaptureSelectingWorld), .. (!language ? (Tool[])[] : [CompileTool(), LibraryTool(), TestTool()]), .. ((agents is null) ? [] : agents.Tools())];
    /// <summary>Tools this adapter once offered under another name, and what answers in their place.</summary>
    internal static readonly (string Name, string Now)[] RetiredTools = [
        ("puck_world_start_wait", "puck_wait (a start's operationId names it)"),
    ];
    // The refusal of a call to a tool no one offers: what took a retired name's place, else the offered tools sharing the
    // most words with the name, then every tool.
    internal static string UnknownTool(string? name, IReadOnlyList<Tool> tools) {
        var retired = Array.Find(array: RetiredTools, match: entry => string.Equals(a: entry.Name, b: name, comparisonType: StringComparison.Ordinal));
        string[] Words(string? text) => (text ?? string.Empty).Split(separator: '_', options: StringSplitOptions.RemoveEmptyEntries).Where(predicate: static word => (word != "puck")).ToArray();
        var asked = Words(text: name);
        var near = tools.Select(selector: tool => (tool.Name, Shared: Words(text: tool.Name).Intersect(second: asked).Count()))
            .Where(predicate: static entry => (entry.Shared > 0)).OrderByDescending(keySelector: static entry => entry.Shared).ThenBy(keySelector: static entry => entry.Name, comparer: StringComparer.Ordinal)
            .Take(count: 3).Select(selector: static entry => entry.Name).ToArray();

        return $"Unknown tool '{name}'." +
            ((retired.Name is not null) ? $" It is now {retired.Now}." : ((near.Length > 0) ? $" Nearest: {string.Join(separator: ", ", values: near)}." : string.Empty)) +
            $" Tools: {string.Join(separator: ", ", values: tools.Select(selector: static tool => tool.Name))}.";
    }
    // The directory the operation records live in: beside the Worlds' attachment files the adapter follows.
    private static string RecordsDirectory(string target) => Path.Combine(path1: (Directory.Exists(path: target) ? target : (Path.GetDirectoryName(path: Path.GetFullPath(path: target)) ?? Path.GetTempPath())), path2: "puck-mcp-operations");

    /// <summary>Waits on the same record as a cross-session puck_wait, without a tool-call deadline.
    /// A full record path works even when a sandbox gives its shell a separate temporary directory.</summary>
    public static async Task<JsonElement?> WaitForRecordAsync(string record, CancellationToken cancellationToken) {
        var path = Path.IsPathFullyQualified(path: record);
        var id = (path ? Path.GetFileNameWithoutExtension(path: record) : record);
        var directory = (path ? Path.GetDirectoryName(path: record) : RecordsDirectory(target: Path.GetTempPath()));
        if ((directory is null) || (path && (Path.GetExtension(path: record) != ".json"))) { return null; }
        // The records live beside the Worlds' attachment files, so a record whose session ended can still ask its World.
        using var attachment = new OperatorAttachment(clock: TimeProvider.System, target: (Path.GetDirectoryName(path: directory) ?? directory));
        using var operations = new OperatorOperations(clock: TimeProvider.System, directory: directory, outcome: attachment.OutcomeAsync);
        var answer = await operations.AwaitAsync(id: id, window: TimeSpan.MaxValue, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        if (answer?.StructuredContent is not { } data) { return null; }
        if (!answer.Content.OfType<ImageContentBlock>().Any()) { return data; }
        var result = JsonNode.Parse(json: data.GetRawText())!.AsObject();
        result["imagePath"] = Path.Combine(path1: directory, path2: $"{id}.png");
        return JsonElement.Parse(json: result.ToJsonString());
    }
    // A call's parameters with its window as waitMs, for a tool that reads the window as an argument.
    private static CallToolRequestParams WithWindow(CallToolRequestParams parameters, TimeSpan window) {
        if (!OperatorCallWindow.Waits(tool: parameters.Name) || (parameters.Arguments?.ContainsKey(key: "waitMs") == true)) { return parameters; }
        var arguments = new Dictionary<string, JsonElement>(collection: (parameters.Arguments ?? new Dictionary<string, JsonElement>()), comparer: StringComparer.Ordinal) {
            ["waitMs"] = JsonSerializer.SerializeToElement(value: (int)window.TotalMilliseconds, jsonTypeInfo: OperatorMcpJson.Default.Int32),
        };

        return new CallToolRequestParams { Arguments = arguments, Meta = parameters.Meta, Name = parameters.Name };
    }
    // Admits a console script or capture as an operation on its World's lane and waits for it as long as the window
    // allows. Argument refusals and a World that cannot be reached answer at once, with nothing admitted.
    private static async Task<CallToolResult> DispatchAsync(CallToolRequestParams parameters, OperatorAttachment attachment, OperatorOperations operations, TimeProvider clock, TimeSpan window, CancellationToken cancellationToken) {
        var input = InputOf(tool: parameters.Name, local: true);

        if (!input.TryRead(arguments: parameters.Arguments, invalid: out var refused, read: out var read)) {
            return Error($"Invalid argument: {input.Explain(arguments: parameters.Arguments, invalid: refused, tool: parameters.Name)}", unknown: false);
        }
        var selector = read.Text(name: "world")?.Trim();
        var (client, refusal) = await attachment.ResolveAsync(cancellationToken: cancellationToken, world: selector).ConfigureAwait(continueOnCapturedContext: false);

        if (client is null) { return Error(refusal!, unknown: false); }
        var reached = ((selector is null) ? Reference(info: client.Endpoint) : (OperatorMcpWorldRef?)null);
        var exec = (parameters.Name == "puck_exec");
        // The work starts here, so the pending answer already names the operation it waits behind.
        var operation = operations.Admit(
            inline: true,
            kind: (exec ? "exec" : "capture"),
            run: (operation, stop) => attachment.RunOnAsync(
                call: (lane, token) => {
                    // The operation ahead could have closed this connection. Nothing from this one has reached
                    // the World, and reopening here would run it outside the ordering its caller relied on.
                    if (lane.IsClosed) {
                        return Task.FromResult(result: Error($"Operation {operation.Id} was not run. Its attachment closed before its turn, so it changed nothing.", unknown: false, world: reached));
                    }
                    operation.Stage = "running";
                    return CallAsync(lane, parameters, clock, token, key: operation.Id, world: reached, selectsWorld: true).AsTask();
                },
                cancellationToken: stop,
                client: client,
                holder: operation.Id,
                queued: ahead => operation.Stage = ((ahead is null) ? "queued" : $"queued behind {ahead}")
            ),
            shape: (response, closed) => Answer(closed: closed, filter: FilterOf(read: read, refusal: out _), response: response, world: reached),
            summary: (exec ? Summary(command: read.Text(name: "command")!) : $"capture {read.Text(name: "mode") ?? ControlCapture.Settled}{((read.Integer(name: "tick") is { } tick) ? $" tick {tick}" : string.Empty)}"),
            world: Reference(info: client.Endpoint)
        );

        return await operations.AwaitAsync(cancellationToken: cancellationToken, operation: operation, window: window).ConfigureAwait(continueOnCapturedContext: false);
    }
    // A script's first console line, clipped, and how many more it holds.
    private static string Summary(string command) {
        var lines = command.Split(separator: '\n').Select(selector: static line => line.Trim()).Where(predicate: static line => ((line.Length > 0) && !line.StartsWith(value: '#'))).ToArray();
        var first = ((lines.Length == 0) ? string.Empty : lines[0]);

        return $"{((first.Length > 80) ? (first[..80] + "…") : first)}{((lines.Length > 1) ? $" (+{lines.Length - 1} lines)" : string.Empty)}";
    }
    // Waits for an operation by id, cancelling it first when asked.
    private static async Task<CallToolResult> WaitAsync(IDictionary<string, JsonElement>? arguments, OperatorAgents? agents, OperatorOperations operations, TimeSpan window, CancellationToken cancellationToken) {
        var input = ((agents is null) ? WaitArguments : WaitWithRelays);
        if (!input.TryRead(arguments: arguments, invalid: out var refused, read: out var read)) {
            return Error($"Invalid argument: {input.Explain(arguments: arguments, invalid: refused, tool: "puck_wait")}", unknown: false);
        }
        var id = read.Text(name: "operationId")?.Trim();
        var relay = read.Text(name: "relay")?.Trim();
        if ((id is null) == (relay is null)) { return Error("Give exactly one of operationId or relay (any leg id).", unknown: false); }
        if (relay is not null) {
            if (read.Flag(name: "cancel")) { return Error("To cancel the wait, give its operationId. To stop a leg, use puck_agent_stop.", unknown: false); }
            var operation = operations.Follow(id: relay, run: async (_, stop) => {
                var answer = await agents!.WaitRelay(relay, stop).ConfigureAwait(continueOnCapturedContext: false);
                if (answer.Data is not { } data) { return Error(answer.Text, unknown: false); }
                var result = new JsonObject { ["kind"] = "relay", ["status"] = "completed", ["relay"] = JsonNode.Parse(json: data.GetRawText()) };
                return new CallToolResult { Content = [new TextContentBlock { Text = answer.Text }], IsError = false, StructuredContent = JsonElement.Parse(json: result.ToJsonString()) };
            });
            return await operations.AwaitAsync(cancellationToken: cancellationToken, operation: operation, window: window).ConfigureAwait(continueOnCapturedContext: false);
        }
        ArgumentNullException.ThrowIfNull(argument: id);

        if (read.Flag(name: "cancel")) {
            if (!operations.TryGet(id: id, operation: out var running)) {
                return Error($"Refused: '{id}' names no operation of this session, so nothing was cancelled; only the session that runs an operation can cancel it.", unknown: false);
            }
            if (!running.Work.IsCompleted) {
                try { running.Stop.Cancel(); } catch (ObjectDisposedException) when (running.Work.IsCompleted) { }
            }
        }
        return (await operations.AwaitAsync(cancellationToken: cancellationToken, id: id, window: window).ConfigureAwait(continueOnCapturedContext: false))
            ?? Error($"Refused: no operation has id '{id}' in this session or in the records earlier sessions left (the newest 512 are kept, in {operations.Directory}); puck_worlds lists this session's.", unknown: false);
    }

    /// <summary>Serves the tools until EOF or cancellation, independent of any World's lifetime. Each call runs on the
    /// current attachment, opening one first when there is none: to the capability file <paramref name="target"/>
    /// names, or to the newest World in the directory it names that answers. A call whose attachment closes
    /// is never replayed: its World is asked what it came to, and the next call attaches anew, so a World restart needs
    /// no adapter restart.</summary>
    /// <param name="target">A World's private capability file, or a directory of them whose newest answering World
    /// each attachment follows; Worlds publish theirs in the user's temporary directory.</param>
    /// <param name="input">MCP JSON-RPC input, with a 64 KiB line ceiling.</param>
    /// <param name="output">Protocol-only output. The adapter owns and closes both streams on shutdown. A reply waits for
    /// the client to drain it however long that takes; only a write the client's end refuses closes the adapter.</param>
    /// <param name="cancellationToken">Adapter shutdown.</param>
    /// <param name="clock">Drives every adapter-side deadline: the attachment's connect and handshake, each call, and the
    /// control connection's own call deadline. <see langword="null"/> is
    /// <see cref="TimeProvider.System"/>. The World's side runs its deadlines on its own clock.</param>
    /// <param name="launch">The checkout and GPU lease <c>puck_world_start</c> boots Worlds with, or
    /// <see langword="null"/> for an adapter outside any checkout, whose start is refused. Every World the adapter
    /// started is stopped when it shuts down.</param>
    /// <param name="advertiseLanguage">A front routes language requests to a separately activated engine worker.</param>
    /// <param name="language">The checkout's language services <c>puck_compile</c> and <c>puck_library</c> run, or
    /// <see langword="null"/> for an adapter that offers neither tool.</param>
    /// <param name="agents">Shared coding-agent operations, omitted outside a checkout.</param>
    /// <param name="toolTimeout">How long the client waits for one tool call, as its configuration names it, or
    /// <see langword="null"/> for the client's known default; a call that waits for an operation answers pending just
    /// before it.</param>
    public static async Task RunAsync(string target, Stream input, Stream output, CancellationToken cancellationToken = default, TimeProvider? clock = null, OperatorWorldLaunch? launch = null, OperatorLanguage? language = null, OperatorAgents? agents = null, TimeSpan? toolTimeout = null, bool advertiseLanguage = false) {
        ArgumentException.ThrowIfNullOrEmpty(target);
        clock ??= TimeProvider.System;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: cancellationToken);
        using var attachment = new OperatorAttachment(
            clock: clock,
            target: target
        );
        // Disposing the Worlds ends the session's operations first (pending starts stop what they launched), then stops
        // its Worlds, both while the attachments still stand, so a World this adapter started is asked to quit while it
        // is still attached.
        using var operations = new OperatorOperations(clock: clock, directory: RecordsDirectory(target: target), outcome: attachment.OutcomeAsync);
        using var worlds = new OperatorWorlds(clock: clock, launch: launch, operations: operations);
        using var bounded = new BoundedMcpInput(
            input,
            () => { attachment.Dispose(); lifetime.Cancel(); }
        );
        await using var transport = new WholeReplyMcpTransport(
            bounded,
            output,
            bounded.Fail,
            lifetime.Token
        );
        using var interruptIo = lifetime.Token.Register(callback: () => { bounded.Dispose(); output.Dispose(); });
        await using var server = McpServer.Create(
            transport,
            // No revision is pinned: a pinned one turns the initialize handshake off, and an editor or an agent
            // harness opens with it. The server answers whichever revision the client speaks.
            new McpServerOptions {
                ServerInfo = new() { Name = "puck-operator", Version = "1.0.0" },
                ServerInstructions = Instructions,
                Filters = new() {
                    Request = new() { CallToolFilters = [Progress(clock: clock), next => async (context, token) => WithJsonText(result: await next(context, token).ConfigureAwait(continueOnCapturedContext: false))] },
                    Message = new() {
                        IncomingFilters = [next => (context, token) => {
                    bounded.MessageConsumed();
                    OperatorMcpJson.ValidateParameters(message: context.JsonRpcMessage);
                    return next(
                        context,
                        token
                    );
                }],
                    },
                },
                Handlers = new() {
                    ListToolsHandler = (_, _) => ValueTask.FromResult(result: new ListToolsResult { Tools = Tools(language: advertiseLanguage || (language is not null), agents: agents) }),
                    CallToolHandler = async (context, token) => {
                        var name = context.Params?.Name;
                        // The window this call waits for its operation: its own waitMs, the one its front handed down, or
                        // just under what this endpoint's client waits for a tool call.
                        var window = OperatorCallWindow.Of(parameters: context.Params, own: OperatorCallWindow.For(
                            client: OperatorCallWindow.ClientOf(parameters: context.Params, session: context.Server.ClientInfo),
                            configured: toolTimeout));

                        if ((agents is not null) && (name?.StartsWith(value: "puck_agent", comparisonType: StringComparison.Ordinal) == true)) {
                            return await agents.CallAsync(parameters: WithWindow(parameters: context.Params!, window: window), token: token).ConfigureAwait(continueOnCapturedContext: false);
                        }
                        if ((name == "puck_compile") && (language is not null)) {
                            return await CompileAsync(arguments: context.Params!.Arguments, cancellationToken: token, language: language).ConfigureAwait(continueOnCapturedContext: false);
                        }
                        if ((name == "puck_library") && (language is not null)) {
                            return await LibraryAsync(arguments: context.Params!.Arguments, cancellationToken: token, language: language).ConfigureAwait(continueOnCapturedContext: false);
                        }
                        if ((name == "puck_test") && (language is not null)) {
                            return await TestAsync(arguments: context.Params!.Arguments, cancellationToken: token, language: language, operations: operations, window: window).ConfigureAwait(continueOnCapturedContext: false);
                        }
                        switch (name) {
                            case "puck_worlds":
                                return ListWorlds(arguments: context.Params!.Arguments, attachment: attachment, operations: operations, worlds: worlds);
                            case "puck_world_start":
                                return await worlds.StartAsync(arguments: context.Params!.Arguments, attachment: attachment, cancellationToken: token, window: window).ConfigureAwait(continueOnCapturedContext: false);
                            case "puck_wait":
                                return await WaitAsync(agents: agents, arguments: context.Params!.Arguments, cancellationToken: token, operations: operations, window: window).ConfigureAwait(continueOnCapturedContext: false);
                            case "puck_world_stop":
                                return await worlds.StopAsync(arguments: context.Params!.Arguments, attachment: attachment, cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
                            case "puck_exec" or "puck_capture_frame":
                                return await DispatchAsync(attachment: attachment, cancellationToken: token, clock: clock, operations: operations, parameters: context.Params!, window: window).ConfigureAwait(continueOnCapturedContext: false);
                            default:
                                throw new McpProtocolException(errorCode: McpErrorCode.InvalidParams, message: UnknownTool(name: name, tools: Tools(language: advertiseLanguage || (language is not null), agents: agents)));
                        }
                    },
                },
            }
        );

        try { await server.RunAsync(cancellationToken: lifetime.Token).ConfigureAwait(continueOnCapturedContext: false); } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        if (bounded.Failure is { } failure) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(source: failure).Throw(); }
    }
}
