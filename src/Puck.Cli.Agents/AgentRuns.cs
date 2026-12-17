using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary>A request to start an agent run.</summary>
/// <param name="Cli">The CLI's name or alias.</param>
/// <param name="Worktree">The directory the agent works in.</param>
/// <param name="Prompt">The first turn's prompt.</param>
/// <param name="Model">The model to ask for, or <see langword="null"/> for the CLI's default.</param>
/// <param name="Effort">The effort to ask for, or <see langword="null"/> for the CLI's default.</param>
/// <param name="Id">The run's name, or <see langword="null"/> to name it from the CLI and the time.</param>
/// <param name="TimeoutMinutes">When the supervisor stops each turn, or <see langword="null"/> for never.</param>
/// <param name="Extra">Further CLI arguments every turn passes.</param>
public sealed record AgentStartRequest(string Cli, string Worktree, string Prompt, string? Model = null, string? Effort = null, string? Id = null, int? TimeoutMinutes = null, IReadOnlyList<string>? Extra = null);

/// <summary>An operation's answer: the run's status, or why the operation was refused.</summary>
/// <param name="Status">The run's status, or <see langword="null"/> when refused before there was one.</param>
/// <param name="Refusal">Why the operation was refused, or <see langword="null"/>.</param>
public sealed record AgentAnswer(JsonObject? Status, string? Refusal);

/// <summary>
/// The operations on agent runs that <c>puck agents</c> and the Operator's <c>puck_agent_*</c> tools share: start a run,
/// read its status, wait for its turn to end, continue it with another turn, stop it, and list them. A run's state is
/// only what its store records and its processes show, so any process (another agent, another session, the CLI after the
/// MCP adapter that started the run has gone) reads and drives it the same way.
/// </summary>
/// <param name="store">The run store.</param>
/// <param name="clock">The clock every time and wait runs on.</param>
public sealed class AgentRuns(AgentRunStore store, TimeProvider clock) {
    /// <summary>A run's states, as <see cref="StatusAsync"/> reports them.</summary>
    public static readonly IReadOnlyList<string> States = ["running", "succeeded", "failed", "stopped", "timed-out", "lost"];
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(seconds: 2);
    // How long a launch, from its prompt written to its supervisor recorded, can take: a first launch of a build copies
    // the CLI into the store before the supervisor starts.
    private static readonly TimeSpan LaunchGrace = TimeSpan.FromMinutes(minutes: 2);
    /// <summary>Gets the store.</summary>
    public AgentRunStore Store => store;

    /// <summary>Starts a run: records it, writes its first prompt and starts the supervisor that runs its first turn.</summary>
    /// <param name="request">The run.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status, or the refusal.</returns>
    public async Task<AgentAnswer> StartAsync(AgentStartRequest request, CancellationToken cancellationToken = default) {
        if (AgentCli.Named(name: request.Cli) is not { } cli) { return Refused(why: $"names no CLI: {request.Cli} (one of {string.Join(separator: ", ", values: AgentCli.All.Select(selector: static known => known.Name))})."); }
        if (!Directory.Exists(path: request.Worktree)) { return Refused(why: $"the worktree {request.Worktree} does not exist."); }
        if (string.IsNullOrWhiteSpace(value: request.Prompt)) { return Refused(why: "the prompt is empty."); }
        if ((request.Id is { } named) && !AgentRunStore.IsValidId(id: named)) { return Refused(why: $"{named} is no run name: letters, digits, '-', '_' and '.', starting with a letter or digit, at most 80 characters."); }
        try { ChildProcess.FindExecutable(name: cli.Name); } catch (FileNotFoundException) { return Refused(why: $"{cli.Product} ({cli.Name}) is not installed on this machine: it is not on PATH."); }
        var worktree = Path.GetFullPath(path: request.Worktree);
        var head = await CliGit.ReadOnlyAsync(arguments: ["rev-parse", "HEAD"], cancellationToken: cancellationToken, repository: worktree).ConfigureAwait(continueOnCapturedContext: false);
        var now = clock.GetUtcNow();
        var id = (request.Id ?? $"{cli.Name}-{now:yyyyMMdd-HHmmss}");
        var run = new AgentRunRecord(BaseCommit: ((head.ExitCode == 0) ? head.Stdout.Trim() : null), Cli: cli.Name, CreatedUtc: now, Effort: request.Effort, Extra: (request.Extra ?? []), Id: id, Machine: Environment.MachineName, Model: request.Model, Worktree: worktree);

        for (var suffix = 2; !store.TryCreate(run: run); suffix++) {
            if (request.Id is not null) { return Refused(why: $"a run named {request.Id} already exists; name another or continue it with send."); }
            run = run with { Id = $"{id}-{suffix}" };
        }
        return await LaunchAsync(cancellationToken: cancellationToken, prompt: request.Prompt, run: run, session: null, timeoutMinutes: request.TimeoutMinutes, turn: 1).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Continues a run with another turn in the same CLI session.</summary>
    /// <param name="id">The run.</param>
    /// <param name="prompt">The turn's prompt.</param>
    /// <param name="timeoutMinutes">When the supervisor stops the turn, or <see langword="null"/> for never.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status, or the refusal.</returns>
    public async Task<AgentAnswer> SendAsync(string id, string prompt, int? timeoutMinutes = null, CancellationToken cancellationToken = default) {
        if ((store.Run(id: id) is not { } run) || (AgentCli.Named(name: run.Cli) is not { } cli)) { return Refused(why: $"no run is named {id}."); }
        if (string.IsNullOrWhiteSpace(value: prompt)) { return Refused(why: "the prompt is empty."); }
        var last = store.LastTurn(id: id);

        if (last == 0) { return Refused(why: $"No turn of {id} has launched yet."); }
        if (Running(id: id, turn: last)) { return Refused(why: $"turn {last} of {id} is still running; wait for it or stop it first."); }
        var session = Enumerable.Range(start: 1, count: last).Select(selector: turn => Reading(cli: cli, id: id, turn: turn).Session).FirstOrDefault(predicate: static found => (found is not null));

        if (session is null) { return Refused(why: $"{id} never reported a session to continue; start a new run instead."); }
        return await LaunchAsync(cancellationToken: cancellationToken, prompt: prompt, run: run, session: session, timeoutMinutes: timeoutMinutes, turn: (last + 1)).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Stops a run's running turn: records it stopped, then ends the agent's whole process tree and its supervisor.</summary>
    /// <param name="id">The run.</param>
    /// <returns>The run's status, or the refusal.</returns>
    public async Task<AgentAnswer> StopAsync(string id) {
        if ((store.Run(id: id) is not { } run) || (AgentCli.Named(name: run.Cli) is null)) { return Refused(why: $"no run is named {id}."); }
        var turn = store.LastTurn(id: id);

        if (turn == 0) { return Refused(why: $"No turn of {id} has launched yet."); }
        if (State(id: id, turn: turn).State != "running") { return await AnswerAsync(id: id).ConfigureAwait(continueOnCapturedContext: false); }
        store.TryWriteEnd(end: new AgentEndRecord(Detail: "stopped by puck agents stop", EndedUtc: clock.GetUtcNow(), ExitCode: null, Reason: "stopped"), id: id, turn: turn);
        // Ending the supervisor closes the turn's job, which ends every process the agent started, an orphaned background
        // task included; the agent's own tree is ended too where there is no job.
        if (store.Turn(id: id, turn: turn) is { } launch) { Kill(processId: launch.SupervisorId, startTicks: launch.SupervisorStartTicks); }
        if (store.Process(id: id, turn: turn) is { } agent) { Kill(processId: agent.ProcessId, startTicks: agent.StartTicks); }
        return await AnswerAsync(id: id).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Waits for a run's latest turn to end, or for <paramref name="timeout"/>.</summary>
    /// <param name="id">The run.</param>
    /// <param name="timeout">How long to wait; <see langword="null"/> waits until the turn ends.</param>
    /// <param name="cancellationToken">Ends the wait early.</param>
    /// <returns>The run's status when the wait ended, or the refusal.</returns>
    public async Task<AgentAnswer> WaitAsync(string id, TimeSpan? timeout, CancellationToken cancellationToken = default) {
        if ((store.Run(id: id) is not { } run) || (AgentCli.Named(name: run.Cli) is null)) { return Refused(why: $"no run is named {id}."); }
        if (store.LastTurn(id: id) == 0) { return Refused(why: $"No turn of {id} has launched yet."); }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token: cancellationToken);

        if (timeout is { } bound) { limit.CancelAfter(delay: bound); }
        while (Running(id: id, turn: store.LastTurn(id: id)) && !limit.IsCancellationRequested) {
            try { await Task.Delay(cancellationToken: limit.Token, delay: PollInterval, timeProvider: clock).ConfigureAwait(continueOnCapturedContext: false); } catch (OperationCanceledException) { }
        }
        return await AnswerAsync(id: id).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Reads every run's status, newest last.</summary>
    /// <param name="running">Whether to list only runs whose latest turn is running.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The statuses.</returns>
    public async Task<IReadOnlyList<JsonObject>> ListAsync(bool running, CancellationToken cancellationToken = default) {
        List<JsonObject> statuses = [];

        foreach (var id in store.Ids()) {
            cancellationToken.ThrowIfCancellationRequested();
            if (running && !Running(id: id, turn: store.LastTurn(id: id))) { continue; }
            if (await StatusAsync(cancellationToken: cancellationToken, id: id, brief: true).ConfigureAwait(continueOnCapturedContext: false) is { } status) { statuses.Add(item: status); }
        }
        return statuses;
    }
    /// <summary>Reads a run's status: its record, its latest turn's state and what the agent last did, said and spent, the
    /// commits its worktree gained since it started, and where its logs are.</summary>
    /// <param name="id">The run.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <param name="brief">Whether to skip Git and log paths and clip the last message.</param>
    /// <returns>The status, or <see langword="null"/> when no run is named <paramref name="id"/>.</returns>
    public async Task<JsonObject?> StatusAsync(string id, CancellationToken cancellationToken = default, bool brief = false) {
        if ((store.Run(id: id) is not { } run) || (AgentCli.Named(name: run.Cli) is not { } cli)) { return null; }
        var turn = store.LastTurn(id: id);
        var launch = store.Turn(id: id, turn: turn);
        var (state, end) = State(id: id, turn: turn);
        var reading = Reading(cli: cli, id: id, turn: turn);
        var session = (reading.Session ?? launch?.Session);
        var error = reading.Error;

        if ((state == "failed") && (error is null) && (end?.Reason == "exited")) {
            var tail = Tail(path: store.ErrorsOf(id: id, turn: turn));

            error = $"{cli.Name} exited {end.ExitCode} without ending its turn{((tail is null) ? "." : $": {tail}")}";
        }
        if ((state == "failed") && (error is null) && (end?.Reason == "not-started")) { error = end.Detail; }
        if (state == "lost") {
            error = (((launch is null) && (store.Process(id: id, turn: turn) is null))
                ? "the turn's launch never recorded a supervisor: whoever launched it was ended mid-launch."
                : "the turn's supervisor is gone and recorded no end: the machine restarted, or its process was ended from outside.");
        }
        var status = new JsonObject {
            ["id"] = run.Id,
            ["cli"] = run.Cli,
            ["state"] = state,
            ["worktree"] = run.Worktree,
            ["model"] = run.Model,
            ["effort"] = run.Effort,
            ["session"] = session,
            ["turn"] = turn,
            ["createdUtc"] = run.CreatedUtc,
            ["machine"] = run.Machine,
            ["startedUtc"] = launch?.CreatedUtc,
            ["endedUtc"] = end?.EndedUtc,
            ["exitCode"] = end?.ExitCode,
            ["peakCommitGb"] = ((end?.PeakCommitGb is { } peak) ? Math.Round(digits: 2, value: peak) : null),
            ["detached"] = launch?.Detached,
            ["events"] = reading.Events,
            ["activity"] = reading.Activity,
            ["error"] = error,
            ["usage"] = reading.Usage?.DeepClone(),
        };

        if (!brief || (state != "running")) { status["message"] = (brief ? Clip(text: reading.Message, length: 400) : reading.Message); }
        if (!brief && run.BaseCommit is { } baseCommit && Directory.Exists(path: run.Worktree)) {
            var log = await CliGit.ReadOnlyAsync(arguments: ["log", "--reverse", "--format=%h%x09%s", $"{baseCommit}..HEAD"], cancellationToken: cancellationToken, repository: run.Worktree).ConfigureAwait(continueOnCapturedContext: false);
            var changes = await CliGit.ReadOnlyAsync(arguments: ["status", "--porcelain", "--untracked-files=normal"], cancellationToken: cancellationToken, repository: run.Worktree).ConfigureAwait(continueOnCapturedContext: false);

            if (log.ExitCode == 0) {
                status["commits"] = new JsonArray([.. log.Stdout.Split(separator: '\n', options: StringSplitOptions.RemoveEmptyEntries).Select(selector: static line => line.TrimEnd(trimChar: '\r').Split(count: 2, separator: '\t')).Select(selector: static fields => (JsonNode)new JsonObject { ["commit"] = fields[0], ["subject"] = ((fields.Length > 1) ? fields[1] : string.Empty) })]);
            }
            if (changes.ExitCode == 0) { status["uncommittedFiles"] = changes.Stdout.Split(separator: '\n', options: StringSplitOptions.RemoveEmptyEntries).Length; }
        }
        if (!brief) {
            status["files"] = new JsonObject {
                ["prompt"] = store.PromptOf(id: id, turn: turn),
                ["events"] = store.EventsOf(id: id, turn: turn),
                ["stderr"] = store.ErrorsOf(id: id, turn: turn),
                ["supervisor"] = store.SupervisorLogOf(id: id, turn: turn),
            };
        }
        return status;
    }

    // Records a turn's prompt, starts its detached supervisor, then records the launch.
    private async Task<AgentAnswer> LaunchAsync(AgentRunRecord run, int turn, string prompt, string? session, int? timeoutMinutes, CancellationToken cancellationToken) {
        var promptPath = store.PromptOf(id: run.Id, turn: turn);

        try {
            using var file = new FileStream(access: FileAccess.Write, mode: FileMode.CreateNew, path: promptPath, share: FileShare.None);
            using var writer = new StreamWriter(stream: file);

            writer.Write(value: prompt);
        } catch (IOException) when (File.Exists(path: promptPath)) {
            return Refused(why: $"turn {turn} of {run.Id} was launched by someone else at the same time.");
        }
        try {
            // A worker can be forcibly retired with Kill(entireProcessTree: true). Breaking away from a job
            // does not sever that parent chain. Wait for a short-lived launcher to start and record the
            // supervisor, then exit, so the supervisor is no longer in the worker's tree when we answer.
            var (executable, arguments) = Self(arguments: AgentSupervisor.Arguments(store: store, id: run.Id, turn: turn, session: session, timeoutMinutes: timeoutMinutes));
            var launch = await ChildProcess.RunAsync(arguments: [.. arguments, "--launch"], fileName: executable, input: string.Empty,
                workingDirectory: run.Worktree, cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);

            if (store.Turn(id: run.Id, turn: turn) is null) { throw new IOException(message: $"launcher exited {launch.ExitCode} without recording the turn: {launch.Stderr.Trim()}"); }
        } catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) {
            store.TryWriteEnd(end: new AgentEndRecord(Detail: $"the supervisor did not start: {exception.Message}", EndedUtc: clock.GetUtcNow(), ExitCode: null, Reason: "not-started"), id: run.Id, turn: turn);
            return Refused(why: $"the supervisor did not start: {exception.Message}");
        }
        return await AnswerAsync(cancellationToken: cancellationToken, id: run.Id).ConfigureAwait(continueOnCapturedContext: false);
    }
    private async Task<AgentAnswer> AnswerAsync(string id, CancellationToken cancellationToken = default) {
        var status = await StatusAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false);

        return ((status is null) ? Refused(why: $"No status is available for {id}.") : new AgentAnswer(Refusal: null, Status: status));
    }
    // Waiting and filtering need no event stream: a turn with no end record is running exactly when something shows it
    // alive (Live), and one with an end record is not.
    private bool Running(string id, int turn) => ((store.End(id: id, turn: turn) is null) && Live(id: id, turn: turn));
    // The state of one turn: running while it is alive and no end is recorded; otherwise what the end record and the CLI's
    // own end-of-turn event say.
    private (string State, AgentEndRecord? End) State(string id, int turn) {
        var end = store.End(id: id, turn: turn);

        if (end is null) {
            if (Live(id: id, turn: turn)) { return ("running", null); }
            // The supervisor can finish between the end-record read and the liveness check.
            if ((end = store.End(id: id, turn: turn)) is null) { return ("lost", null); }
        }
        return (end.Reason switch {
            "stopped" => "stopped",
            "timed-out" => "timed-out",
            "exited" when (store.Run(id: id) is { } run) && (AgentCli.Named(name: run.Cli) is { } cli) && Reading(cli: cli, id: id, turn: turn).Succeeded => "succeeded",
            _ => "failed",
        }, end);
    }
    // Whether a turn with no end record is alive: its supervisor (or, when its launcher ended before recording the launch,
    // the agent the supervisor recorded) still runs, or it is being launched now. A run with no turn is one whose first launch is writing its prompt.
    private bool Live(string id, int turn) {
        var now = clock.GetUtcNow();

        if (turn == 0) { return ((store.Run(id: id) is { } run) && ((now - run.CreatedUtc) < LaunchGrace)); }
        if (store.Turn(id: id, turn: turn) is { } launch) { return Alive(processId: launch.SupervisorId, startTicks: launch.SupervisorStartTicks); }
        if (store.Process(id: id, turn: turn) is { } agent) { return Alive(processId: agent.ProcessId, startTicks: agent.StartTicks); }
        return ((now.UtcDateTime - File.GetLastWriteTimeUtc(path: store.PromptOf(id: id, turn: turn))) < LaunchGrace);
    }
    private AgentTurnReading Reading(AgentCli cli, string id, int turn) => cli.Read(lines: store.Events(id: id, turn: turn));
    private string? Tail(string path) {
        try {
            if (!File.Exists(path: path)) { return null; }
            using var stream = new FileStream(access: FileAccess.Read, mode: FileMode.Open, path: path, share: (FileShare.ReadWrite | FileShare.Delete));
            using var reader = new StreamReader(stream: stream);
            var lines = reader.ReadToEnd().Split(separator: '\n', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            return ((lines.Length == 0) ? null : Clip(text: string.Join(separator: " | ", values: lines.TakeLast(count: 3)), length: 400));
        } catch (IOException) {
            return null;
        }
    }
    private static string? Clip(string? text, int length) => ((text is null) || (text.Length <= length)) ? text : (text[..(length - 1)] + "…");
    private static AgentAnswer Refused(string why) => new(Refusal: why, Status: null);
    // This CLI, invoked again with other arguments from its private copy in the store (SupervisorCopy), under the dotnet
    // host that runs this process or the one on PATH.
    private (string Executable, string[] Arguments) Self(string[] arguments) {
        var host = Environment.ProcessPath;
        var dotnet = ((host is not null) && Path.GetFileNameWithoutExtension(path: host).Equals(value: "dotnet", comparisonType: StringComparison.OrdinalIgnoreCase)) ? host : ChildProcess.FindExecutable(name: "dotnet");

        return (dotnet, [Path.Combine(path1: SupervisorCopy(), path2: CliPaths.ToolAssembly), .. arguments]);
    }
    // A supervisor lives as long as its turn, hours at times, and holds every assembly it runs from: run from a build
    // output it would stop the next build replacing them, and run from the installed global tool it would stop the next
    // reinstall. So it runs from a private copy of this CLI in the store, made once for each build of it (named by its
    // entry assembly's size and time) and published whole by a rename, so a half copy is never run.
    private string SupervisorCopy() {
        var source = AppContext.BaseDirectory;
        var entry = new FileInfo(fileName: Path.Combine(path1: source, path2: CliPaths.ToolAssembly));
        var name = $"{entry.LastWriteTimeUtc.Ticks:x}-{entry.Length:x}";
        var copies = Path.Combine(path1: store.Root, path2: ".cli");
        var copy = Path.Combine(path1: copies, path2: name);

        if (File.Exists(path: Path.Combine(path1: copy, path2: CliPaths.ToolAssembly))) { return copy; }
        // One adapter process can start several runs concurrently, including its first two on this build.
        var staging = Path.Combine(path1: copies, path2: $".{name}.{Guid.NewGuid():N}");

        CliFiles.CopyDirectory(destination: staging, intoEmpty: true, source: source);
        try {
            Directory.Move(destDirName: copy, sourceDirName: staging);
        } catch (IOException) when (File.Exists(path: Path.Combine(path1: copy, path2: CliPaths.ToolAssembly))) {
            // Another launch published the same build first.
            Puck.Confinement.ConfinedDirectory.RemoveTree(path: staging);
        }
        return copy;
    }
    private static bool Alive(int processId, long startTicks) {
        try {
            using var process = Process.GetProcessById(processId: processId);

            return (!process.HasExited && (process.StartTime.ToUniversalTime().Ticks == startTicks));
        } catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) {
            return false;
        }
    }
    internal static void Kill(int processId, long startTicks) {
        try {
            using var process = Process.GetProcessById(processId: processId);

            if (process.StartTime.ToUniversalTime().Ticks == startTicks) { process.Kill(entireProcessTree: true); }
        } catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Serializes an answer's status for text output: the fields a reader scans first, one per line.</summary>
    /// <param name="status">The status.</param>
    /// <returns>The text.</returns>
    public static string Describe(JsonObject status) {
        var text = new System.Text.StringBuilder();

        text.Append(value: $"{status["id"]}  {status["cli"]}  {status["state"]}  turn {status["turn"]}  events {status["events"]}");
        if (status["session"] is { } session) { text.Append(value: $"  session {session}"); }
        if (status["commits"] is JsonArray commits) { text.Append(value: $"  commits {commits.Count}"); }
        if (status["uncommittedFiles"] is { } dirty) { text.Append(value: $"  uncommitted {dirty}"); }
        text.Append(value: '\n').Append(value: $"  worktree {status["worktree"]}");
        if (status["activity"] is { } activity) { text.Append(value: '\n').Append(value: $"  last step: {activity}"); }
        if (status["error"] is { } error) { text.Append(value: '\n').Append(value: $"  error: {error}"); }
        if (status["commits"] is JsonArray listed) {
            foreach (var commit in listed) { text.Append(value: '\n').Append(value: $"  commit {commit?["commit"]} {commit?["subject"]}"); }
        }
        if (status["message"] is JsonValue message) { text.Append(value: '\n').Append(value: "  message:").Append(value: '\n').Append(value: message.GetValue<string>()); }
        return text.ToString();
    }

    /// <summary>The JSON options a status is written with.</summary>
    public static JsonSerializerOptions JsonOptions => AgentRunStore.Json;
}
