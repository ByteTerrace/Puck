using Puck.Abstractions;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using ModelContextProtocol.Protocol;

using Puck.Confinement;
using Puck.Hosting;

namespace Puck.Mcp;

/// <summary>What the Operator adapter needs to start Worlds: the checkout it serves and the CLI's World launch.</summary>
/// <param name="Checkout">The adapter's own Puck checkout, the default checkout a start boots from; its repository's
/// worktrees are the only other checkouts a start accepts.</param>
/// <param name="Start">Starts one World through the CLI's one World launch: it resolves the World build of the checkout's
/// current sources (built only when no earlier run built them, with Vulkan SPIR-V when the World needs it), takes the
/// machine's GPU lease for a windowed World, waits for the host admission, and launches the World with its standard streams
/// redirected and unread, in the job that ends it with the adapter. It reports each stage it waits in through its action
/// (<c>building</c>, <c>quiet</c> and the reservation's wait lines for a start for measurement, <c>gpu-lease</c>,
/// <c>host-admission</c>, then the admission's own wait text) and answers the started
/// process, or a refusal naming why none started; a cancelled start launches nothing it does not stop.</param>
public sealed record OperatorWorldLaunch(
    string Checkout,
    Func<OperatorWorldRequest, Action<string>, CancellationToken, Task<OperatorWorldStart>> Start
);
/// <summary>One World a <c>puck_world_start</c> asks for.</summary>
/// <param name="Checkout">The checkout the World boots from.</param>
/// <param name="Document">The world document or package to boot.</param>
/// <param name="Backend">The backend to boot on, or <see langword="null"/> to let the document decide.</param>
/// <param name="CacheDirectory">The World's device-cache root, or <see langword="null"/> for its per-user default.</param>
/// <param name="CaptureTool">The GPU capture tool to load before device creation, or <see langword="null"/>.</param>
/// <param name="Holder">The GPU lease holder's name.</param>
/// <param name="Lane">The lane the GPU lease is held for, or <see langword="null"/> for the holder's first word.</param>
/// <param name="Windowed">Whether the World opens a window and a device.</param>
/// <param name="OwnerPlay">Whether the World opens the machine's physical input devices, for the owner to play in.</param>
/// <param name="Paused">Whether the World boots paused.</param>
/// <param name="Lockstep">Whether the World boots in lockstep.</param>
/// <param name="StateDirectory">The World's own state directory.</param>
/// <param name="Wait">How long the start waits for its turn (the GPU lease queue and the host's headroom) before it is refused, the start's own timeout.</param>
/// <param name="TemporaryDirectory">The temporary directory the World publishes its attachment in, the one the adapter
/// follows.</param>
/// <param name="Listen">The endpoint the World listens on for peers, or <see langword="null"/> for the document's.</param>
/// <param name="Connect">The remote authority the World's seat joins at boot, or <see langword="null"/> for none.</param>
/// <param name="AuthorityNamespace">With <paramref name="Connect"/>, the authority namespace the remote must prove at its handshake;
/// otherwise this run's own, in place of the document's <c>host.authorityNamespace</c>; <see langword="null"/> for the document's.</param>
/// <param name="FederationKeyFile">The file holding the key the World signs federation claims with, or
/// <see langword="null"/> for none.</param>
/// <param name="FederationSubject">The subject the World signs its federation claims under (<c>--federation-subject</c>), which
/// its peers' admission rows name; <see langword="null"/> for the document's namespace, else the boot instance's name.</param>
/// <param name="ConnectKey">With <paramref name="Connect"/>, the remote authority's lowercase SHA-256 transport key fingerprint
/// (<c>--connect-key</c>) the destination is authenticated by; <see langword="null"/> for the document's admission rows.</param>
/// <param name="Width">The window's client width in pixels, or <see langword="null"/> for the document's.</param>
/// <param name="Height">The window's client height in pixels, or <see langword="null"/> for the document's.</param>
/// <param name="FrameBar">The device profile whose frame bar sizes the window (<c>--frame-bar</c>): a profile's name, or
/// <c>auto</c> for the adapter's own; <see langword="null"/> for none.</param>
/// <param name="WithheldGpu">The optional GPU capabilities the device is created without (<c>--withhold-gpu</c>), as
/// <see cref="Puck.Abstractions.Gpu.GpuOptionalCapabilitiesSpelling"/> spells them; <see langword="null"/> for none.</param>
/// <param name="DebugLayers">The validation the device is created with (<c>--debug-layers</c>), or
/// <see cref="Puck.Abstractions.Gpu.GpuValidation.Off"/> for none.</param>
/// <param name="Environment">The driver and profiler environment variables the World runs with, each admitted by
/// <see cref="OperatorWorlds.AdmitsEnvironment"/>; <see langword="null"/> for none.</param>
/// <param name="Measure">Whether the World is started for measurement: under the machine's quiet reservation, held for its
/// whole life, so its timing readings can stamp quiet.</param>
/// <param name="Unbounded">Whether the window boots able to present unbounded (<c>--unbounded-presentation</c>); it begins
/// paced, and <c>world.unbounded</c> turns unbounded presentation on and off. Requires <paramref name="Windowed"/>.</param>
/// <param name="Direct3DAgility">Whether the World's build carries the Direct3D 12 Agility SDK in its <c>D3D12</c> folder
/// (<c>-p:PuckDirect3DAgility=true</c>), so its Direct3D 12 devices come from that runtime; the build without it uses the
/// operating system's.</param>
public sealed record OperatorWorldRequest(string Checkout, string Document, Puck.World.WorldBackendPreference? Backend, string? CacheDirectory, string? CaptureTool, string Holder, string? Lane,
    bool Windowed, bool OwnerPlay, bool Paused, bool Lockstep, string StateDirectory, string TemporaryDirectory, TimeSpan Wait,
    string? Listen = null, string? Connect = null, string? AuthorityNamespace = null, string? FederationKeyFile = null, string? FederationSubject = null, string? ConnectKey = null, int? Width = null, int? Height = null, string? FrameBar = null,
    IReadOnlyList<string>? WithheldGpu = null, Puck.Abstractions.Gpu.GpuValidation DebugLayers = Puck.Abstractions.Gpu.GpuValidation.Off,
    IReadOnlyDictionary<string, string>? Environment = null, bool Measure = false, bool Direct3DAgility = false, bool Unbounded = false);
/// <summary>A started World, or why none started.</summary>
/// <param name="Process">The started World, its streams redirected and unread, or <see langword="null"/> when none started.</param>
/// <param name="Build">The full path of the <c>Puck.World.dll</c> it runs, or <see langword="null"/>.</param>
/// <param name="Lease">Holds the World's build in its store and, for a windowed World, the GPU lease; released once the World
/// has exited.</param>
/// <param name="Refusal">Why no World started, or <see langword="null"/>.</param>
public sealed record OperatorWorldStart(Process? Process, string? Build, IDisposable? Lease, string? Refusal);

/// <summary>
/// The Worlds the Operator adapter started: <c>puck_world_start</c> boots one from the build of a checkout's current
/// sources (built first when no earlier run built them, never an older binary), and
/// <c>puck_world_stop</c> ends one of these by its recorded process and nothing else. A started World passes
/// <c>--devices none</c> unless the owner-play option names otherwise, gets its own state directory and
/// <c>--control</c>, and a windowed one holds the GPU lease until it exits. Disposal stops every World still running,
/// so none outlives the adapter that started it.
/// </summary>
internal sealed class OperatorWorlds(OperatorWorldLaunch? launch, TimeProvider clock) : IDisposable {
    // Admission includes the fair GPU queue: six twenty-minute verification lanes can exceed a thirty-minute cap.
    internal const int MaxStartMilliseconds = 7_200_000;
    // How long a start that names no deadline may take, build, lease and admission waits included.
    private const int DefaultStartMilliseconds = 900_000;
    // The world a start boots when it names none: the gallery, the composition every change is proven on (AGENTS.md,
    // "Puck's purpose").
    internal const string DefaultDocument = "worlds/gallery/gallery.puck";
    /// <summary>The prefixes of the environment variables a start may hand its World (<c>environment</c>): the GPU
    /// drivers' and their compilers' debug and profiling switches (Mesa's RADV and ACO, the Vulkan loader's layers, AMD's
    /// tools), which are read from the environment alone. No other variable passes, so a start cannot redirect the World's
    /// files, temporary directory or runtime.</summary>
    internal static readonly string[] EnvironmentPrefixes = ["RADV_", "ACO_", "MESA_", "VK_", "AMD_"];

    /// <summary>Returns whether a start may set the environment variable <paramref name="name"/> for its World: a name
    /// of upper-case letters, digits and underscores under one of <see cref="EnvironmentPrefixes"/>.</summary>
    /// <param name="name">The variable's name.</param>
    /// <returns><see langword="true"/> when the variable passes.</returns>
    internal static bool AdmitsEnvironment(string name) =>
        EnvironmentPrefixes.Any(predicate: prefix => (name.StartsWith(value: prefix, comparisonType: StringComparison.Ordinal) && (name.Length > prefix.Length))) &&
        name.All(predicate: static character => (char.IsAsciiLetterUpper(c: character) || char.IsAsciiDigit(c: character) || (character == '_')));
    /// <summary>The longest single wait on a pending start, in milliseconds; the same ceiling a console call has.</summary>
    internal const int MaxWaitMilliseconds = 120_000;

    /// <summary>The arguments <c>puck_world_start</c> takes.</summary>
    internal static readonly McpInput StartArguments = new(
        McpParameter.Text(name: "document", description: "World package, .puck source, or JSON: relative to the checkout (its worlds/), or an absolute path such as a tree puck federate staged.", @default: DefaultDocument),
        McpParameter.Text(name: "checkout", description: "Absolute path to the adapter's checkout (default) or a worktree of its repository."),
        McpParameter.Shaped(name: "backend", admits: static value => ((value.ValueKind == JsonValueKind.String) && (Puck.World.WorldBackendTokens.Parse(token: value.GetString()) is not null)),
            schema: """{"type":"string","enum":["directx","vulkan"],"description":"Graphics backend (--backend); vulkan builds SPIR-V."}"""),
        McpParameter.Text(name: "cacheDir", description: "Absolute path of a private device-cache root (--cache-dir): held compiles, compiled worlds and baked meshes live in subdirectories of it. An empty directory boots as a machine's first boot does, baking every mesh; omitted, the World uses the per-user cache.", admits: AbsolutePath),
        McpParameter.Choice(name: "captureTool", description: "Load the capture tool before device creation and name GPU objects; requires windowed. PIX requires Direct3D 12. Capture settled frames with gpu.capture.", values: ["pix", "renderdoc"]),
        McpParameter.Shaped(name: "withholdGpu",
            admits: static value => ((OperatorMcpServer.StringsOf(value: value) is { } names) && names.All(predicate: static name => Puck.Abstractions.Gpu.GpuOptionalCapabilitiesSpelling.TryParse(capability: out _, name: name)) && (names.Distinct(comparer: StringComparer.Ordinal).Count() == names.Length)),
            schema: $$$"""{"type":"array","minItems":1,"uniqueItems":true,"items":{"type":"string","enum":{{{OperatorMcpServer.JsonStrings(values: Puck.Abstractions.Gpu.GpuOptionalCapabilitiesSpelling.All)}}}},"description":"Optional GPU capabilities the device is created without (--withhold-gpu), so the path each replaces runs on the same device: ray-query (inline ray queries and acceleration structures), mapped-buffers (buffers backed a chunk at a time). Requires windowed."}"""),
        McpParameter.Shaped(name: "debugLayers",
            admits: static value => ((value.ValueKind == JsonValueKind.String) && Puck.Abstractions.Documents.EnumWireName<Puck.Abstractions.Gpu.GpuValidation>.TryParse(name: (value.GetString() ?? string.Empty), value: out _)),
            schema: $$$"""{"type":"string","enum":{{{OperatorMcpServer.JsonStrings(values: [.. Enum.GetValues<Puck.Abstractions.Gpu.GpuValidation>().Select(selector: static level => Puck.Abstractions.Documents.EnumWireName<Puck.Abstractions.Gpu.GpuValidation>.Of(value: level))])}}},"description":"Create the device under its backend's validation (--debug-layers): basic is the API layer ([vulkan-debug] or [d3d12-debug] lines, read with host.log); full adds GPU-assisted validation and makes every frame much slower; off creates it without. Requires windowed."}"""),
        McpParameter.Flag(name: "windowed", description: "Boot windowed under the GPU lease instead of headless."),
        McpParameter.Integer(name: "width", description: "Window client width in pixels (--width), such as 2560 for the RTX 4070's frame bar; requires windowed. Omitted, the document's host.width decides.", maximum: 16384, minimum: 64),
        McpParameter.Integer(name: "height", description: "Window client height in pixels (--height), such as 1440; requires windowed. Omitted, the document's host.height decides.", maximum: 16384, minimum: 64),
        McpParameter.Text(name: "frameBar", description: "Open the window at a device profile's frame bar (--frame-bar), the size that device's frame time is judged at (render.devices' frameBar, such as 2560x1440 for rtx4070 and 1920x1080 for rtx2060): auto for the profile this machine's adapter selects, or a profile's name; requires windowed, and the World refuses it beside width or height.",
            admits: static named => named.All(predicate: static character => (char.IsAsciiLetterOrDigit(c: character) || (character is '-' or '_' or '.')))),
        McpParameter.Flag(name: "paused", description: "Pause the boot instance before host startup (--paused), so no simulation tick precedes attachment; useful for repeatable cold bakes. Resume with world.rate resume."),
        McpParameter.Flag(name: "lockstep", description: "Pin presentation clocks to completed simulation ticks before host startup (--lockstep); combine with paused for identical cold-bake inputs."),
        McpParameter.Flag(name: "measure", description: "Start the World for measurement: take the machine's quiet reservation (it drains every heavy, build and GPU holder, then waits for 30 seconds of idle machine and records the background load as its baseline) and hold it for the World's whole life, so its timing readings (host.frames, world.gpu-timing, world.iteration, the bake's seconds) stamp quiet instead of no verdict. It holds back every other lane's heavy, build and GPU work until the World stops."),
        McpParameter.Flag(name: "unbounded", description: "Boot the window able to present unbounded (--unbounded-presentation): immediate presentation that begins paced. world.unbounded on|off then removes or restores the present timer and the refresh wait while the World runs, and on, the GPU queue never idles between frames. Take a pass or kernel-tree timing at a pose with it on: paced, the passes cost more for the frames after any idle gap, so a window's mean mixes two GPU states. Requires windowed."),
        McpParameter.Flag(name: "ownerPlay", description: "Open physical input devices (--devices all) when the owner asked to play."),
        McpParameter.Flag(name: "direct3dAgility", description: "Build the World with Microsoft's Direct3D 12 Agility SDK in its D3D12 folder (-p:PuckDirect3DAgility=true), so its Direct3D 12 devices come from that runtime instead of the operating system's (the [d3d12] runtime line says which). A different build than one without, kept apart in the build store."),
        McpParameter.Flag(name: "pins", description: "Run world.pins restore once the World accepts its attachment, replaying the pins a puck_world_stop with pins saved for the same document (window size and place, levers, camera, operator state writes, seat body registers such as noclip, seat poses); its answer is the result's output."),
        McpParameter.Text(name: "holder", description: "GPU lease holder name when windowed; defaults to the checkout's directory name.", admits: OneLine),
        McpParameter.Text(name: "lane", description: "The lane the GPU lease rotates between; defaults to the first word of holder, or the checkout's directory name when neither is given.", admits: OneLine),
        McpParameter.Text(name: "listen", description: "An ip:port the World listens on for peers (--listen); omitted, the document decides.", admits: static text => System.Net.IPEndPoint.TryParse(s: text, result: out _)),
        McpParameter.Text(name: "connect", description: "An ip:port of a remote authority the seat joins at boot (--connect).", admits: static text => System.Net.IPEndPoint.TryParse(s: text, result: out _)),
        McpParameter.Text(name: "authorityNamespace", description: "The authority namespace of the world this run plays (--authority-namespace). With connect, the namespace the remote must prove at its handshake, which a seat joining a remote authority must name; otherwise this run's own, in place of the document's host.authorityNamespace.", admits: OneLine),
        McpParameter.Text(name: "federationKeyFile", description: "Absolute path of the PKCS8 ECDSA P-256 key file the World signs federation claims with (--federation-key-file).", admits: static text => (AbsolutePath(text: text) && File.Exists(path: text))),
        McpParameter.Text(name: "federationSubject", description: "The subject the World signs its federation claims under (--federation-subject), which its peers' admission rows name; needs federationKeyFile. Absent uses the document's host.authorityNamespace, else the boot instance's name.", admits: OneLine),
        McpParameter.Text(name: "connectKey", description: "With connect and federationKeyFile, the remote authority's lowercase SHA-256 transport key fingerprint (--connect-key): the peer= value of its [world.listen: bound …] line. The destination is authenticated by that key alone.",
            admits: static text => (Puck.Abstractions.ContentDigest.IsHex(text: text) && (text.ToLowerInvariant() == text)), pattern: "^[0-9a-f]{64}$"),
        McpParameter.Shaped(name: "environment", admits: static value => (value.ValueKind == JsonValueKind.Object),
            schema: $$$"""{"type":"object","additionalProperties":{"type":"string"},"propertyNames":{"pattern":"^({{{string.Join(separator: '|', value: EnvironmentPrefixes)}}})[A-Z0-9_]+$"},"description":"Driver and profiler environment variables the World runs with, such as RADV_THREAD_TRACE=1 or RADV_THREAD_TRACE_TRIGGER for a RADV thread trace, MESA_*/RADV_*/ACO_* debug switches, VK_* loader and layer settings, or AMD_* profiling; any other name is refused, so a start cannot redirect the World's files or runtime."}"""),
        McpParameter.Integer(name: "timeoutMs", description: "Deadline in milliseconds for this start, including its build, lease and admission waits, through the booted World accepting an attachment.", maximum: MaxStartMilliseconds, minimum: 1, @default: DefaultStartMilliseconds)
    );
    /// <summary>The arguments <c>puck_world_start_wait</c> takes.</summary>
    internal static readonly McpInput WaitArguments = new(
        McpParameter.Text(name: "startId", description: "The startId puck_world_start returned.", required: true),
        McpParameter.Integer(name: "timeoutMs", description: "How long this call waits for the start, in milliseconds.", maximum: MaxWaitMilliseconds, minimum: 1, @default: 20_000)
    );
    /// <summary>The arguments <c>puck_world_stop</c> takes.</summary>
    internal static readonly McpInput StopArguments = new(
        McpParameter.Text(name: "world", description: "The started World's processId or attachmentId; name it or startId."),
        McpParameter.Text(name: "startId", description: "A start's startId: a pending start is cancelled, stopping any World it launched, and a finished one's World is stopped; name it or world."),
        McpParameter.Integer(name: "timeoutMs", description: "Grace period in milliseconds before killing the process tree.", maximum: ControlLimits.TimeoutMilliseconds, minimum: 1, @default: 30_000),
        McpParameter.Flag(name: "pins", description: "Run world.pins save before quit, into the file the World keys by its document, so a later puck_world_start with pins restores them; its answer is the result's output.")
    );

    // A value a start passes on a command line or into a lease record: one line, with no NUL.
    private static bool OneLine(string text) => (text.IndexOfAny(anyOf: ['\r', '\n', '\0']) < 0);
    private static bool AbsolutePath(string text) => (Path.IsPathFullyQualified(path: text) && OneLine(text: text));

    private static readonly TimeSpan AttachPoll = TimeSpan.FromMilliseconds(milliseconds: 250);
    private static readonly TimeSpan DisposeGrace = TimeSpan.FromSeconds(seconds: 10);
    private readonly ConcurrentDictionary<int, Started> m_started = new();
    private readonly ConcurrentDictionary<string, (CancellationTokenSource Stop, Task<CallToolResult> Work, StartProgress Progress)> m_starts = new();
    private readonly CancellationTokenSource m_shutdown = new();

    private int m_runs;

    // Where an admitted start is, for the poll that finds it unfinished: the stage it is in, when it was admitted, and the
    // log of the process it launched once there is one.
    private sealed class StartProgress(long begun) {
        public readonly long Begun = begun;
        public volatile string Stage = "building";
        public volatile string? StderrLog;
    }

    private sealed class Started(Process process, string document, string checkout, string build, string runDirectory, IDisposable? lease, bool leased) {
        public string? AttachmentId;

        public readonly Process Process = process;
        public readonly string Build = build;
        public readonly string Checkout = checkout;
        public readonly string Document = document;
        public readonly string RunDirectory = runDirectory;
        public readonly string StderrLog = Path.Combine(path1: runDirectory, path2: "stderr.log");
        public readonly string StdoutLog = Path.Combine(path1: runDirectory, path2: "stdout.log");
        public readonly string StateDirectory = Path.Combine(path1: runDirectory, path2: "state");
        public IDisposable? Lease = lease;
        public readonly bool Leased = leased;
        public Task Exited = Task.CompletedTask;
    }

    /// <summary>Gets whether this adapter started the World a process id names.</summary>
    /// <param name="processId">The World's process id.</param>
    /// <returns><see langword="true"/> for a World this adapter started that has not been stopped.</returns>
    public bool Owns(int processId) => m_started.ContainsKey(key: processId);

    /// <summary>The starts still pending: their ids, stages and seconds since admission. A successful start registers its
    /// World before its task completes, so a caller that reads these before <see cref="Owned"/> sees a start that
    /// completes between the two reads as its pending id, its World, or both, never neither.</summary>
    internal OperatorMcpPendingStart[] Pending() => [.. m_starts.Where(predicate: static start => !start.Value.Work.IsCompleted)
        .Select(selector: start => new OperatorMcpPendingStart(ElapsedSeconds: ((int)clock.GetElapsedTime(startingTimestamp: start.Value.Progress.Begun).TotalSeconds),
            Stage: start.Value.Progress.Stage, StartId: start.Key))];
    /// <summary>The live Worlds this adapter started whose start has finished: each one's process, the attachment it
    /// answered its start on, and its document. A World still booting is its pending start's.</summary>
    internal (int ProcessId, string AttachmentId, string Document)[] Owned() => [.. m_started.Values
        .Where(predicate: static started => (!started.Process.HasExited && (started.AttachmentId is not null)))
        .Select(selector: static started => (started.Process.Id, started.AttachmentId!, started.Document))];

    /// <summary>Stops every World this adapter started: each is asked to quit, then its process tree is killed.</summary>
    public void Dispose() {
        m_shutdown.Cancel();
        // The canceled starts are this adapter's own work: they settle through the door, and a start's failure is rethrown.
        Abstractions.Waiting.HostWaits.SettleResult(reason: new Abstractions.Waiting.WaitReason(Subsystem: "mcp", WaitsFor: "an operator's canceled World starts"), source: "Puck.Mcp", task: Task.WhenAll(tasks: m_starts.Values.Select(selector: start => start.Work)));
        foreach (var started in m_started.Values) {
            try {
                _ = Stop(grace: DisposeGrace, started: started);
            } catch (Exception error) when ((error is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)) { }
        }
        foreach (var start in m_starts.Values) { start.Stop.Dispose(); }
        m_shutdown.Dispose();
    }
    /// <summary>Validates a start and returns its pending id. A session-owned job builds and boots the World.</summary>
    /// <param name="arguments">The tool's arguments.</param>
    /// <param name="attachment">The adapter's attachments, which the World's must join.</param>
    /// <param name="cancellationToken">Cancels admission; an admitted job belongs to the session.</param>
    /// <returns>A pending start id, or a refusal.</returns>
    public async Task<CallToolResult> StartAsync(IDictionary<string, JsonElement>? arguments, OperatorAttachment attachment, CancellationToken cancellationToken) {
        if (!StartArguments.TryRead(arguments: arguments, invalid: out var refused, read: out var read)) {
            return Refuse(output: $"Invalid argument: {refused}.");
        }
        var backend = ((read.Text(name: "backend") is { } backendToken) ? Puck.World.WorldBackendTokens.Parse(token: backendToken) : null);
        var cacheDirectory = ((read.Text(name: "cacheDir") is { } cacheDir) ? Path.GetFullPath(path: cacheDir) : null);
        var captureTool = read.Text(name: "captureTool");
        var checkoutArgument = read.Text(name: "checkout");
        var document = (read.Text(name: "document") ?? DefaultDocument);
        var holder = read.Text(name: "holder");
        var lane = read.Text(name: "lane");
        var ownerPlay = read.Flag(name: "ownerPlay");
        var paused = read.Flag(name: "paused");
        var lockstep = read.Flag(name: "lockstep");
        var measure = read.Flag(name: "measure");
        var unbounded = read.Flag(name: "unbounded");
        var pins = read.Flag(name: "pins");
        var budget = TimeSpan.FromMilliseconds(milliseconds: (read.Integer(name: "timeoutMs") ?? DefaultStartMilliseconds));
        var windowed = read.Flag(name: "windowed");
        var listen = read.Text(name: "listen");
        var connect = read.Text(name: "connect");
        var authorityNamespace = read.Text(name: "authorityNamespace");
        var federationSubject = read.Text(name: "federationSubject");
        var connectKey = read.Text(name: "connectKey");
        var federationKeyFile = ((read.Text(name: "federationKeyFile") is { } keyFile) ? Path.GetFullPath(path: keyFile) : null);
        var width = (int?)read.Integer(name: "width");
        var height = (int?)read.Integer(name: "height");
        var frameBar = read.Text(name: "frameBar");
        var withheldGpu = ((read.Value(name: "withholdGpu") is { } withheld) ? OperatorMcpServer.StringsOf(value: withheld) : null);
        var debugLayers = (((read.Text(name: "debugLayers") is { } layers) && Puck.Abstractions.Documents.EnumWireName<Puck.Abstractions.Gpu.GpuValidation>.TryParse(name: layers, value: out var level))
            ? level
            : Puck.Abstractions.Gpu.GpuValidation.Off);
        var direct3dAgility = read.Flag(name: "direct3dAgility");
        Dictionary<string, string>? environment = null;

        // Each variable is judged by name so a refusal says which one and what passes.
        if (read.Value(name: "environment") is { } variables) {
            environment = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
            foreach (var variable in variables.EnumerateObject()) {
                if (!AdmitsEnvironment(name: variable.Name) || (variable.Value.ValueKind != JsonValueKind.String) || !OneLine(text: variable.Value.GetString()!)) {
                    return Refuse(output: $"Refused environment variable {variable.Name}: a start passes only string values of driver and profiler variables named {string.Join(separator: ", ", values: EnvironmentPrefixes.Select(selector: static prefix => (prefix + "*")))}.");
                }
                environment[variable.Name] = variable.Value.GetString()!;
            }
        }

        if (((width is not null) || (height is not null) || (frameBar is not null)) && !windowed) {
            return Refuse(output: "A width, height or frameBar requires windowed: true.");
        }
        if ((captureTool is not null) && !windowed) {
            return Refuse(output: "A captureTool requires windowed: true.");
        }
        if (unbounded && !windowed) {
            return Refuse(output: "Unbounded presentation is a window's: a headless World presents nothing, so unbounded requires windowed: true.");
        }
        if (((withheldGpu is not null) || (debugLayers != Puck.Abstractions.Gpu.GpuValidation.Off)) && !windowed) {
            return Refuse(output: "A withholdGpu or debugLayers names how the GPU device is created, so it requires windowed: true.");
        }
        if ((captureTool == "pix") && (backend == Puck.World.WorldBackendPreference.Vulkan)) {
            return Refuse(output: "PIX captures Direct3D 12; use backend: directx or captureTool: renderdoc.");
        }

        if (launch is null) {
            return Refuse(output: "This adapter serves no Puck checkout, so it starts no World; run it from a checkout's build (build/mcp/puck-mcp.ps1).");
        }
        if (!attachment.Follows) {
            return Refuse(output: "This adapter is pinned to one World by --attach, so a World it started could not be reached; run it without --attach to start Worlds.");
        }

        var (checkout, refusal) = await CheckoutAsync(cancellationToken: cancellationToken, requested: checkoutArgument).ConfigureAwait(continueOnCapturedContext: false);

        if (checkout is null) {
            return Refuse(output: refusal!);
        }

        // A start that names neither holds the lease for its checkout's lane, one lane per worktree.
        lane ??= ((holder is null) ? Path.GetFileName(path: Path.TrimEndingDirectorySeparator(path: checkout)) : null);
        holder ??= lane!;
        // What a start pins to the checkout is the build, never where the document lies: a document is data the World
        // compiles and validates at boot, resolving its references from its own directory, so a tree staged outside the
        // checkout (puck federate's) boots as one under worlds/ does, and one whose references do not resolve
        // exits before its attachment with the World's own refusal.
        var path = Path.GetFullPath(path: Path.Combine(path1: checkout, path2: document));

        if (!(File.Exists(path: path) || Directory.Exists(path: path))) {
            return Refuse(output: $"Refused: {path} is not a world document or package.");
        }

        var id = Guid.NewGuid().ToString(format: "N");

        lock (m_starts) {
            // Retain the last results for repeatable polls, without accumulating an unbounded session history.
            foreach (var old in m_starts.Where(predicate: entry => entry.Value.Work.IsCompleted).Take(count: Math.Max(val1: 0, val2: (m_starts.Count - 63)))) {
                if (m_starts.TryRemove(key: old.Key, value: out var removed)) { removed.Stop.Dispose(); }
            }
            if (m_starts.Count >= 64) { return Refuse("This session already has 64 active starts; wait or cancel one before starting another."); }
            var stop = CancellationTokenSource.CreateLinkedTokenSource(token: m_shutdown.Token);
            var progress = new StartProgress(begun: clock.GetTimestamp());

            m_starts[id] = (stop, Task.Run(function: async () => {
                using var deadline = new OperationDeadline(
                    caller: stop.Token,
                    timeout: budget,
                    timeProvider: clock
                );
                CallToolResult result;

                try {
                    result = await StartWorldAsync(checkout, path, backend, cacheDirectory, captureTool, holder, lane, windowed, ownerPlay, paused, lockstep, measure, unbounded, listen, connect, authorityNamespace, federationKeyFile, federationSubject, connectKey, width, height, frameBar, withheldGpu, debugLayers, direct3dAgility, environment, pins, budget, attachment, progress, deadline.Token).ConfigureAwait(continueOnCapturedContext: false);
                } catch (OperationCanceledException) {
                    result = Refuse($"Start {id} was cancelled or reached its {Seconds(budget: budget)}-second deadline; any World it launched was stopped.");
                } catch (Exception error) {
                    result = Refuse($"Start {id} failed: {error.Message}");
                }
                var data = JsonNode.Parse(result.StructuredContent!.Value.GetRawText())!;

                data["startId"] = id;
                result.StructuredContent = JsonElement.Parse(data.ToJsonString());
                return result;
            }), progress);
        }
        return Pending(id: id, progress: m_starts[id].Progress);
    }
    /// <summary>Waits up to <see cref="MaxWaitMilliseconds"/> for an admitted start. A request cancellation only ends the poll;
    /// <c>puck_world_stop</c> cancels a start.</summary>
    public async Task<CallToolResult> WaitStartAsync(IDictionary<string, JsonElement>? arguments, CancellationToken cancellationToken) {
        // A missing or empty startId names no start, so it answers as an unknown one does.
        if (!WaitArguments.TryRead(arguments: arguments, invalid: out var refused, read: out var read) && (refused != "startId")) {
            return Refuse($"Invalid argument: {refused}.");
        }
        var id = read.Text(name: "startId");
        var milliseconds = (int)(read.Integer(name: "timeoutMs") ?? 20_000);

        if ((id is null) || !m_starts.TryGetValue(key: id, value: out var start)) { return Refuse("Unknown startId in this session; inspect puck_worlds before starting again."); }
        try { return await start.Work.WaitAsync(TimeSpan.FromMilliseconds(milliseconds: milliseconds), clock, cancellationToken).ConfigureAwait(continueOnCapturedContext: false); } catch (TimeoutException) { return Pending(id: id, progress: start.Progress); }
    }

    // A pending start's answer: where the start is, how long it has run and, once its World process exists, the last
    // line that process wrote to standard error.
    private CallToolResult Pending(string id, StartProgress progress) {
        var elapsed = ((int)clock.GetElapsedTime(startingTimestamp: progress.Begun).TotalSeconds);
        var stage = progress.Stage;
        var last = ((progress.StderrLog is { } log) ? LastLine(path: log) : null);
        var metadata = Metadata(output: ((last is null) ? null : $"last stderr line: {last}"), started: null, status: "pending", startId: id) with { Stage = stage, ElapsedSeconds = elapsed };

        return Result(metadata: metadata);
    }
    private async Task<CallToolResult> StartWorldAsync(string checkout, string path, Puck.World.WorldBackendPreference? backend, string? cacheDirectory, string? captureTool, string holder, string? lane,
        bool windowed, bool ownerPlay, bool paused, bool lockstep, bool measure, bool unbounded, string? listen, string? connect, string? authorityNamespace, string? federationKeyFile, string? federationSubject, string? connectKey, int? width, int? height, string? frameBar,
        string[]? withheldGpu, Puck.Abstractions.Gpu.GpuValidation debugLayers, bool direct3dAgility, IReadOnlyDictionary<string, string>? environment, bool pins, TimeSpan budget, OperatorAttachment attachment, StartProgress progress, CancellationToken cancellationToken) {
        var runDirectory = Path.Combine(
            path1: attachment.Target,
            path2: "puck-mcp-worlds",
            path3: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Environment.ProcessId}-{Interlocked.Increment(location: ref m_runs)}-{Guid.NewGuid():N}")
        );
        var state = Path.Combine(path1: runDirectory, path2: "state");

        _ = Directory.CreateDirectory(path: state);

        // The launch builds before it takes the GPU lease, so a long build never holds the machine's GPU, and judges the
        // host's headroom with the lease held, so the one start that holds it reads the machine before it takes any.
        OperatorWorldStart start;

        try {
            start = await launch!.Start(
                new OperatorWorldRequest(Backend: backend, CacheDirectory: cacheDirectory, CaptureTool: captureTool, Checkout: checkout, Document: path, Holder: holder, Lane: lane,
                    Lockstep: lockstep, OwnerPlay: ownerPlay, Paused: paused, StateDirectory: state, TemporaryDirectory: attachment.Target, Wait: budget, Windowed: windowed,
                    Listen: listen, Connect: connect, AuthorityNamespace: authorityNamespace, FederationKeyFile: federationKeyFile, FederationSubject: federationSubject, ConnectKey: connectKey, Width: width, Height: height, FrameBar: frameBar, WithheldGpu: withheldGpu, DebugLayers: debugLayers, Direct3DAgility: direct3dAgility, Environment: environment, Measure: measure, Unbounded: unbounded),
                text => progress.Stage = text,
                cancellationToken
            ).ConfigureAwait(continueOnCapturedContext: false);
        } catch {
            RemoveRun(runDirectory: runDirectory);

            throw;
        }

        if (start.Process is not { } process) {
            start.Lease?.Dispose();
            RemoveRun(runDirectory: runDirectory);

            return Refuse(output: (start.Refusal ?? "Refused: no World was started."));
        }

        var begun = clock.GetTimestamp();
        var started = new Started(build: start.Build!, checkout: checkout, document: path, lease: start.Lease, leased: windowed, process: process, runDirectory: runDirectory);

        started.Exited = WatchAsync(clock: clock, started: started);
        m_started[process.Id] = started;

        progress.StderrLog = started.StderrLog;
        progress.Stage = "booting";

        try {
            while (true) {
                cancellationToken.ThrowIfCancellationRequested();

                if (started.Process.HasExited) {
                    _ = Stop(grace: TimeSpan.Zero, started: started);

                    return Refuse(output: $"Refused: World process {started.Process.Id} exited with code {started.Process.ExitCode} before it accepted an attachment.{Tail(path: started.StderrLog)}", started: started);
                }

                var world = await attachment.RunAsync(
                    call: static (client, _) => Task.FromResult<OperatorMcpWorld?>(result: OperatorMcpServer.Describe(info: client.Endpoint)),
                    cancellationToken: cancellationToken,
                    refuse: static _ => null,
                    world: started.Process.Id.ToString(provider: CultureInfo.InvariantCulture)
                ).ConfigureAwait(continueOnCapturedContext: false);

                if (world is { } reached) {
                    started.AttachmentId = reached.AttachmentId;

                    // The World accepts an attachment once it runs, so the restored lines reach the seats it booted.
                    var restored = (pins ? await PinsAsync(attachment: attachment, cancellationToken: cancellationToken, started: started, verb: "restore").ConfigureAwait(continueOnCapturedContext: false) : null);

                    return Result(metadata: Metadata(output: restored, started: started, status: "started", world: reached));
                }
                if (clock.GetElapsedTime(startingTimestamp: begun) >= budget) {
                    _ = Stop(grace: TimeSpan.Zero, started: started);

                    return Refuse(output: $"Refused: World process {started.Process.Id} did not accept an attachment within {Seconds(budget: budget)} s and was stopped.{Tail(path: started.StderrLog)}", started: started);
                }

                await Task.Delay(cancellationToken: cancellationToken, delay: AttachPoll, timeProvider: clock).ConfigureAwait(continueOnCapturedContext: false);
            }
        } catch (OperationCanceledException) {
            var stopped = Stop(grace: TimeSpan.Zero, started: started);

            return Result(metadata: Metadata($"Start was cancelled; World process {started.Process.Id} was stopped.",
                started, status: "refused", stop: stopped));
        } catch {
            _ = Stop(grace: TimeSpan.Zero, started: started);

            throw;
        }
    }

    /// <summary>Stops a World this adapter started, saving its operator pins first when the arguments ask, or cancels a
    /// pending start, stopping any World it launched.</summary>
    /// <param name="arguments">The tool's arguments.</param>
    /// <param name="attachment">The adapter's attachments, through which the pins are saved.</param>
    /// <param name="cancellationToken">Cancels waiting for the World to quit; its process tree is then killed.</param>
    /// <returns>The World's exit or the cancelled start's end, or a refusal that touched nothing.</returns>
    public async Task<CallToolResult> StopAsync(IDictionary<string, JsonElement>? arguments, OperatorAttachment attachment, CancellationToken cancellationToken) {
        const string Name = "Give the processId or attachmentId puck_world_start returned, or a start's startId.";

        if (!StopArguments.TryRead(arguments: arguments, invalid: out var refused, read: out var read)) {
            return Refuse(output: ((refused is "world" or "startId") ? $"Invalid argument: {refused}. {Name}" : $"Invalid argument: {refused}."));
        }
        var selector = read.Text(name: "world")?.Trim();
        var startId = read.Text(name: "startId");
        var timeout = (int)(read.Integer(name: "timeoutMs") ?? 30_000);
        var pins = read.Flag(name: "pins");

        if ((selector is null) == (startId is null)) {
            return Refuse(output: ((selector is null) ? $"Invalid argument: world. {Name}" : "Invalid argument: startId. Name world or startId, not both."));
        }
        if (startId is not null) {
            if (!m_starts.TryGetValue(key: startId, value: out var start)) {
                return Refuse(output: $"Refused: '{startId}' names no start in this session, so nothing was stopped; inspect puck_worlds.");
            }
            var cancelled = !start.Work.IsCompleted;

            if (cancelled) {
                try { start.Stop.Cancel(); } catch (ObjectDisposedException) when (start.Work.IsCompleted) { }
            }
            // A cancelled start stops whatever it launched before its job ends; one that finished first is stopped
            // through the World it started.
            var ended = await start.Work.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            var data = ended.StructuredContent!.Value;

            if ((data.GetProperty(propertyName: "status").GetString() == "started") && data.TryGetProperty(propertyName: "processId", value: out var launched)) {
                selector = launched.GetInt32().ToString(provider: CultureInfo.InvariantCulture);
            } else if (cancelled) {
                // The start's own end says what it stopped: the World's exit and logs when it had launched one.
                var run = data.Deserialize(jsonTypeInfo: OperatorMcpJson.Default.OperatorMcpWorldRun);

                return Result(metadata: run with { Build = null, Checkout = null, IsError = false, StateDirectory = null, Status = "stopped" });
            } else {
                return Refuse(output: $"Refused: start {startId} had already ended without a World, so nothing was stopped.");
            }
        }

        var started = m_started.Values.FirstOrDefault(predicate: entry =>
            (string.Equals(a: entry.AttachmentId, b: selector, comparisonType: StringComparison.OrdinalIgnoreCase) ||
            (int.TryParse(s: selector, style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var processId) && (processId == entry.Process.Id))));

        if (started is null) {
            return Refuse(output: $"Refused: '{selector}' names no World this adapter started with puck_world_start, so nothing was stopped; a World it did not start is never touched.");
        }

        // The pins are saved before quit reaches the World, while every home they are read from still stands.
        var saved = ((pins && !started.Process.HasExited) ? await PinsAsync(attachment: attachment, cancellationToken: cancellationToken, started: started, verb: "save").ConfigureAwait(continueOnCapturedContext: false) : null);
        var stopped = await Task.Run(function: () => Stop(started: started, grace: TimeSpan.FromMilliseconds(milliseconds: timeout)), cancellationToken: CancellationToken.None).WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

        return Result(metadata: Metadata(
            output: saved,
            started: started,
            status: "stopped",
            stop: stopped,
            startId: startId
        ));
    }

    // Runs world.pins save or restore on a World this adapter started, through the adapter's attachment, and answers what
    // the World said, or why the line did not run; a refused or failed line never stops the start or the stop it rides.
    // The World keys the pins file by its own source, so a stop and the next start of the same document share it.
    private async Task<string> PinsAsync(OperatorAttachment attachment, Started started, string verb, CancellationToken cancellationToken) {
        var command = $"world.pins {verb}";
        var parameters = new CallToolRequestParams {
            // A restore answers once every line it runs has settled, which a booting windowed World may take a while to tick.
            Arguments = new Dictionary<string, JsonElement> {
                ["command"] = JsonSerializer.SerializeToElement(value: command, jsonTypeInfo: OperatorMcpJson.Default.String),
                ["timeoutMs"] = JsonSerializer.SerializeToElement(value: ControlLimits.TimeoutMilliseconds, jsonTypeInfo: OperatorMcpJson.Default.Int32),
            },
            Name = "puck_exec",
        };

        try {
            var result = await attachment.RunAsync(
                call: (client, token) => OperatorMcpServer.CallAsync(client: client, clock: clock, parameters: parameters, token: token).AsTask(),
                cancellationToken: cancellationToken,
                refuse: static refusal => new CallToolResult { Content = [new TextContentBlock { Text = refusal }], IsError = true },
                world: started.Process.Id.ToString(provider: CultureInfo.InvariantCulture)
            ).ConfigureAwait(continueOnCapturedContext: false);
            var output = (((result.StructuredContent is { } data) && data.TryGetProperty(propertyName: "output", value: out var said) && (said.ValueKind == JsonValueKind.String))
                ? said.GetString()
                : result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);

            return $"{command}: {((result.IsError == true) ? "refused: " : string.Empty)}{output}";
        } catch (Exception error) when ((error is IOException or InvalidDataException or System.Net.Sockets.SocketException or ObjectDisposedException or JsonException)) {
            return $"{command}: not run ({error.Message.TrimEnd('.')})";
        }
    }
    // A deadline's whole seconds, as a refusal names it.
    private static string Seconds(TimeSpan budget) => ((long)budget.TotalSeconds).ToString(provider: CultureInfo.InvariantCulture);
    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: path));
    private static CallToolResult Refuse(string output, Started? started = null) => Result(metadata: Metadata(output: output, started: started, status: "refused"));
    private static OperatorMcpWorldRun Metadata(string? output, Started? started, string status, OperatorMcpWorld? world = null, (int? ExitCode, bool Killed, bool LeaseReleased)? stop = null, string? startId = null) {
        var failed = (status == "refused");

        return new(
            Build: (failed ? started?.Build : null),
            Checkout: (failed ? started?.Checkout : null),
            ElapsedSeconds: null,
            ExitCode: stop?.ExitCode,
            IsError: failed,
            Killed: (stop?.Killed ?? false),
            LeaseReleased: (stop?.LeaseReleased ?? false),
            Output: output,
            ProcessId: started?.Process.Id,
            Stage: null,
            StartId: startId,
            StateDirectory: (failed ? started?.StateDirectory : null),
            Status: status,
            StderrLog: started?.StderrLog,
            StdoutLog: started?.StdoutLog,
            World: world
        );
    }
    private static CallToolResult Result(OperatorMcpWorldRun metadata) {
        var element = JsonSerializer.SerializeToElement(value: metadata, jsonTypeInfo: OperatorMcpJson.Default.OperatorMcpWorldRun);
        var text = metadata.Status switch {
            "pending" => $"pending {metadata.StartId} {metadata.Stage} {metadata.ElapsedSeconds}s",
            "started" => $"started {metadata.ProcessId} {metadata.World?.AttachmentId}{((metadata.Output is { } restored) ? $" {restored}" : string.Empty)}",
            "stopped" => $"stopped {metadata.ProcessId} exit={metadata.ExitCode}{((metadata.Output is { } saved) ? $" {saved}" : string.Empty)}",
            _ => (metadata.Output ?? metadata.Status),
        };

        return new() {
            Content = [new TextContentBlock { Text = text }],
            IsError = metadata.IsError,
            StructuredContent = element,
        };
    }
    // The last nonblank line a World wrote to standard error, or null while it has written none or its log cannot be read.
    private static string? LastLine(string path) => Puck.Hosting.LiveFiles.ReadLines(path: path)?.LastOrDefault();
    // The last lines a World wrote to standard error, for a refusal that says why it never attached.
    private static string Tail(string path) =>
        ((Puck.Hosting.LiveFiles.ReadLines(path: path) is { Length: > 0 } lines)
            ? $"{Environment.NewLine}Last stderr lines:{Environment.NewLine}{string.Join(separator: Environment.NewLine, values: lines.TakeLast(count: 8))}"
            : string.Empty);
    // The checkout a start boots from: the adapter's own, or another worktree of its repository by absolute path.
    private async Task<(string? Checkout, string? Refusal)> CheckoutAsync(string? requested, CancellationToken cancellationToken) {
        var own = Normalize(path: launch!.Checkout);
        var wanted = ((requested is null) ? own : Normalize(path: requested));

        if (string.Equals(a: wanted, b: own, comparisonType: PuckPaths.Comparison)) {
            return (own, null);
        }

        ChildProcessResult listing;

        try {
            listing = await ChildProcess.RunAsync(
                arguments: ["-C", own, "worktree", "list", "--porcelain"],
                cancellationToken: cancellationToken,
                clock: clock,
                fileName: "git",
                // The adapter is already reading its MCP pipe. Git for Windows probes inherited stdin during
                // startup; that probe waits behind the adapter's pending read. Give this noninteractive query EOF.
                input: string.Empty,
                timeout: TimeSpan.FromSeconds(seconds: 30)
            ).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception error) when ((error is InvalidOperationException or System.ComponentModel.Win32Exception)) {
            return (null, $"Refused: git failed to start while listing the worktrees of {own}: {error.Message}");
        }

        if (listing.TimedOut) {
            return (null, $"Refused: git timed out after 30 s while listing the worktrees of {own}; its process tree was stopped. {listing.Stderr.Trim()}");
        }
        if (listing.ExitCode != 0) {
            return (null, $"Refused: git could not list the worktrees of {own} (exit {listing.ExitCode}): {listing.Stderr.Trim()}");
        }

        var worktrees = listing.Stdout.Split(separator: '\n')
            .Where(predicate: static line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: "worktree "))
            .Select(selector: static line => Normalize(path: line["worktree ".Length..].Trim()));

        return (worktrees.Any(predicate: worktree => string.Equals(a: worktree, b: wanted, comparisonType: PuckPaths.Comparison))
            ? (wanted, null)
            : (null, $"Refused: {wanted} is not a checkout of this repository ({own} or one of its worktrees); a start boots only those."));
    }
    // Removes the run directory of a start that launched no World.
    private static void RemoveRun(string runDirectory) {
        try {
            ConfinedDirectory.RemoveTree(path: runDirectory);
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) { }
    }
    // Copies both streams to the run's log files line by line, and releases the lease once the World has exited and both
    // copies have settled through the shared post-exit drain.
    private static async Task WatchAsync(Started started, TimeProvider clock) {
        async Task CopyAsync(StreamReader source, string path) {
            using var reader = source;

            try {
                await using var file = new FileStream(access: FileAccess.Write, bufferSize: 0, mode: FileMode.Create, path: path, share: FileShare.ReadWrite | FileShare.Delete);
                await using var writer = new StreamWriter(stream: file, encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };

                while (await reader.ReadLineAsync().ConfigureAwait(continueOnCapturedContext: false) is { } line) {
                    await writer.WriteLineAsync(value: line).ConfigureAwait(continueOnCapturedContext: false);
                }
            } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) { }
        }

        using var release = new CancellationTokenSource();
        // Both readers open before either copy starts, so each is the sole reader of its pipe from the first byte.
        var output = ChildProcess.OpenOutputReader(reader: started.Process.StandardOutput, release: release.Token);
        var errors = ChildProcess.OpenOutputReader(reader: started.Process.StandardError, release: release.Token);
        Task[] pumps = [
            CopyAsync(path: started.StdoutLog, source: output),
            CopyAsync(path: started.StderrLog, source: errors),
        ];

        try {
            await started.Process.WaitForExitAsync().ConfigureAwait(continueOnCapturedContext: false);
            await ChildProcess.DrainAfterExitAsync(clock: clock, pumps: pumps, release: release).ConfigureAwait(continueOnCapturedContext: false);
        } finally {
            Interlocked.Exchange(location1: ref started.Lease, value: null)?.Dispose();
        }
    }
    // Asks the World to quit, kills its tree once the grace passes, and waits for its lease to release.
    private (int? ExitCode, bool Killed, bool LeaseReleased) Stop(Started started, TimeSpan grace) {
        var killed = false;

        if (!started.Process.HasExited) {
            try {
                started.Process.StandardInput.BaseStream.Write(buffer: "quit\n"u8);
                started.Process.StandardInput.BaseStream.Flush();
            } catch (Exception error) when ((error is IOException or ObjectDisposedException)) { }

            if (!started.Process.WaitForExit(timeout: grace)) {
                killed = true;

                try {
                    started.Process.Kill(entireProcessTree: true);
                } catch (InvalidOperationException) { }

                started.Process.WaitForExit();
            }
        }

        // The exited process's own bookkeeping settles through the door.
        Abstractions.Waiting.HostWaits.SettleResult(reason: new Abstractions.Waiting.WaitReason(Subsystem: "mcp", WaitsFor: "a stopped World's exit to be recorded"), source: "Puck.Mcp", task: started.Exited);
        _ = m_started.TryRemove(key: started.Process.Id, value: out _);

        try {
            ConfinedDirectory.RemoveTree(path: started.StateDirectory);
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) { }

        return (started.Process.ExitCode, killed, started.Leased);
    }
}
