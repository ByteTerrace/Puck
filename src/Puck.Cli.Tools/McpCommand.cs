using System.CommandLine;
using Puck.Cli.Agents;
using Puck.Mcp;

namespace Puck.Cli.Mcp;

// The `puck mcp` verb: serves the Puck operator tools to an MCP client over stdio from a checkout. `operator` is what a
// client launches. Its workers serve the selected builds over private pipes. The remote MCP is the silo's
// (`world host serve --silo <silo.json> --mcp <configuration.json>`), never this verb's.
public static class McpCommand {
    // Starts one World through the CLI's one World launch (WorldLaunch). The build comes from the same content-keyed
    // store `puck test` uses: an unchanged source state reuses its build, a changed one is built once (into
    // the store, never over the checkout's bin/Release, which a running World may hold open), and a concurrent build of one
    // state is shared; a World that opens a device on Vulkan or a backend its document picks builds with SPIR-V, and one started with direct3dAgility carries the Agility SDK's D3D12 folder (a publish drops it otherwise). The build
    // blocks, so it runs on its own thread; a cancelled start abandons it and releases whatever it finishes with. The build
    // comes before the GPU lease, so a long build never holds the machine's GPU.
    private static async Task<OperatorWorldStart> StartWorldAsync(OperatorWorldRequest world, Action<string> stage, CancellationToken cancellationToken) {
        var shape = (world.Windowed ? WorldShape.Windowed : WorldShape.Headless);
        var logs = RunDirectory.CreatePath(prefix: "puck-mcp-build-");

        stage(obj: "building");

        var resolving = Task.Run(function: () => {
            var resolved = WorldLaunch.TryResolve(agility: world.Direct3DAgility, build: out var build, error: out var error, logDirectory: logs, named: null, repositoryRoot: world.Checkout,
                spirv: WorldLaunch.NeedsSpirv(backend: world.Backend, shape: shape), verb: "mcp");

            if (resolved) {
                RunDirectory.TryDelete(path: logs);
            }

            return (Build: build, Error: error);
        }, cancellationToken: CancellationToken.None);
        WorldBuild? build;
        string error;

        try {
            (build, error) = await resolving.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        } catch (OperationCanceledException) {
            _ = resolving.ContinueWith(
                continuationAction: static finished => finished.Result.Build?.Dispose(),
                cancellationToken: CancellationToken.None,
                continuationOptions: TaskContinuationOptions.OnlyOnRanToCompletion,
                scheduler: TaskScheduler.Default
            );

            throw;
        }

        if (build is null) {
            return new OperatorWorldStart(Build: null, Lease: null, Process: null, Refusal: $"Refused: no Release build of {world.Checkout}'s current sources could be made, so no World was started: {error}");
        }

        // A start for measurement takes the machine's quiet reservation first, as `puck lease quiet` does: it drains every
        // heavy, build and gpu holder, waits for an idle machine and records the background load it settled at, and is held
        // with what it drained until the World exits. The World runs beneath this process, so every timing it stamps reads
        // the reservation as its own (Puck.Hosting.QuietReservation).
        CliLease? reservation = null;

        if (world.Measure) {
            string? unsettled;

            stage(obj: "quiet");
            try {
                reservation = await CliLease.AcquireQuietAsync(
                    ancestor: Puck.Hosting.ProcessInspection.IsAncestor,
                    cancellationToken: cancellationToken,
                    checkout: world.Checkout,
                    clock: TimeProvider.System,
                    holder: world.Holder,
                    lane: world.Lane,
                    progress: stage,
                    root: await CliLease.RootAsync(cancellationToken: cancellationToken, checkout: world.Checkout).ConfigureAwait(continueOnCapturedContext: false),
                    wait: (world.Wait ?? CliLease.QuietWait)
                ).ConfigureAwait(continueOnCapturedContext: false);

                var settled = await Puck.Cli.Host.HostQuiet.SettleAsync(cancellationToken: cancellationToken, clock: TimeProvider.System, progress: Console.Error, settle: MeasureSettle, timeout: ((world.Wait ?? CliLease.QuietWait) + MeasureSettle)).ConfigureAwait(continueOnCapturedContext: false);

                unsettled = settled.Refusal;
                if (unsettled is null) { reservation.RecordBaseline(baseline: settled.Baseline); }
            } catch (TimeoutException exception) {
                unsettled = $"the quiet reservation was not granted ({exception.Message})";
            } catch {
                reservation?.Dispose();
                build.Dispose();

                throw;
            }
            if (unsettled is not null) {
                reservation?.Dispose();
                build.Dispose();

                return new OperatorWorldStart(Build: null, Lease: null, Process: null, Refusal: $"Refused: {unsettled}, so no World was started for measurement. Retry the start, or start without measure.");
            }
        }

        WorldLaunch launch;

        try {
            // The host's ordinary queue limit applies unless the caller sets its own overall deadline.
            launch = await WorldLaunch.AdmitAsync(cancellationToken: cancellationToken, request: new WorldLaunchRequest(Artifact: build.Path, Step: "puck_world_start") {
                AdmissionWait = (world.Wait ?? CliLease.DefaultWait),
                Arguments = [
                    "--control",
                    .. (world.Paused ? ["--paused"] : Array.Empty<string>()),
                    .. (world.Lockstep ? ["--lockstep"] : Array.Empty<string>()),
                    .. (world.Unbounded ? ["--unbounded-presentation"] : Array.Empty<string>()),
                    .. ((world.CacheDirectory is { } cache) ? ["--cache-dir", cache] : Array.Empty<string>()),
                    .. ((world.CaptureTool is { } tool) ? ["--capture-tool", tool] : Array.Empty<string>()),
                    .. ((world.Listen is { } listen) ? ["--listen", listen] : Array.Empty<string>()),
                    .. ((world.Connect is { } connect) ? ["--connect", connect] : Array.Empty<string>()),
                    .. ((world.AuthorityNamespace is { } authorityNamespace) ? ["--authority-namespace", authorityNamespace] : Array.Empty<string>()),
                    .. ((world.FederationKeyFile is { } key) ? ["--federation-key-file", key] : Array.Empty<string>()),
                    .. ((world.FederationSubject is { } subject) ? ["--federation-subject", subject] : Array.Empty<string>()),
                    .. ((world.ConnectKey is { } connectKey) ? ["--connect-key", connectKey] : Array.Empty<string>()),
                    .. ((world.Width is { } width) ? ["--width", width.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)] : Array.Empty<string>()),
                    .. ((world.Height is { } height) ? ["--height", height.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)] : Array.Empty<string>()),
                    .. ((world.FrameBar is { } frameBar) ? ["--frame-bar", frameBar] : Array.Empty<string>()),
                    .. (world.WithheldGpu ?? []).SelectMany(selector: static capability => new[] { "--withhold-gpu", capability }),
                    .. ((world.DebugLayers == Puck.Abstractions.Gpu.GpuValidation.Off) ? Array.Empty<string>() : ["--debug-layers", Puck.Abstractions.Documents.EnumWireName<Puck.Abstractions.Gpu.GpuValidation>.Of(value: world.DebugLayers)]),
                ],
                Backend = world.Backend,
                Checkout = world.Checkout,
                // The World publishes its attachment file in its temporary directory, which must be the one the adapter follows.
                // The driver and profiler variables the start admitted come first, so none can name a temporary directory.
                Environment = new Dictionary<string, string?>(collection: (world.Environment ?? new Dictionary<string, string>()).Select(selector: static variable => KeyValuePair.Create(key: variable.Key, value: ((string?)variable.Value))), comparer: StringComparer.Ordinal) { ["TEMP"] = world.TemporaryDirectory, ["TMP"] = world.TemporaryDirectory, ["TMPDIR"] = world.TemporaryDirectory },
                Holder = world.Holder,
                Lane = world.Lane,
                OwnerDevices = world.OwnerPlay,
                Reserved = (reservation is not null),
                Shape = shape,
                StateDirectory = world.StateDirectory,
                WorkingDirectory = world.Checkout,
                World = world.Document,
            }, stage: stage).ConfigureAwait(continueOnCapturedContext: false);
        } catch (TimeoutException exception) {
            reservation?.Dispose();
            build.Dispose();

            return new OperatorWorldStart(Build: null, Lease: null, Process: null, Refusal: $"Refused: the GPU lease was not granted, so no windowed World was started ({exception.Message}). Retry the start, or start headless.");
        } catch (HostAdmissionRefusedException) {
            reservation?.Dispose();
            build.Dispose();

            return new OperatorWorldStart(Build: null, Lease: null, Process: null, Refusal: $"Refused: the host had no disk headroom{(world.Windowed ? " (or its GPU stayed busy)" : string.Empty)} for the {(world.Wait ?? CliLease.DefaultWait).TotalSeconds:0}-second admission wait, so no World was started. Retry the start when `puck lease load` reports CAPACITY.");
        } catch {
            reservation?.Dispose();
            build.Dispose();

            throw;
        }

        try {
            var process = launch.StartRedirected(gpu: out var gpu);

            return new OperatorWorldStart(Build: build.Path, Lease: new Leases(build: build, gpu: gpu, reservation: reservation), Process: process, Refusal: null);
        } catch (Exception exception) when ((exception is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)) {
            reservation?.Dispose();
            build.Dispose();

            return new OperatorWorldStart(Build: null, Lease: null, Process: null, Refusal: $"Refused: the World could not be launched ({exception.Message}).");
        } finally {
            launch.Dispose();
        }
    }

    // How long a measurement start waits for the machine to stay idle before it launches, as `puck measure run` does.
    private static readonly TimeSpan MeasureSettle = TimeSpan.FromSeconds(seconds: 30);

    // The build and leases a started World runs under, released together once it has exited: the GPU lease of a windowed
    // World, or the quiet reservation of one started for measurement.
    private sealed class Leases(WorldBuild build, IDisposable? gpu, IDisposable? reservation) : IDisposable {
        public void Dispose() {
            try {
                try {
                    gpu?.Dispose();
                } finally {
                    reservation?.Dispose();
                }
            } finally {
                build.Dispose();
            }
        }
    }

    // Runs one mode until its client leaves. The root turns Ctrl+C and SIGTERM into the token with no deadline; this adds
    // Ctrl+Break, so every console interrupt is a graceful drain rather than a tear-down mid-session. A failure that stops
    // the serving is named in the adapter log, where the client's server log reads it, and refuses.
    private static async Task<int> HostAsync(Func<CancellationToken, Task<int>> serve, CancellationToken cancellationToken) {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token: cancellationToken);
        ConsoleCancelEventHandler cancel = (_, eventArgs) => {
            eventArgs.Cancel = true;

            stop.Cancel();
        };

        Console.CancelKeyPress += cancel;

        try {
            return await serve(arg: stop.Token).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception error) when ((!stop.IsCancellationRequested && (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or System.Net.Sockets.SocketException or System.Text.Json.JsonException or OperationCanceledException or ArgumentException or InvalidOperationException))) {
            Puck.Mcp.AdapterLog.Write(line: $"puck mcp: {error.Message}");

            return CliExit.Refused;
        } finally {
            Console.CancelKeyPress -= cancel;
        }
    }
    // No session lifetime here: every worker opens the repository's shared store, including after an update. Each answer
    // is the shared service's record, serialized by the same metadata its tool's schema is exported from.
    private static OperatorAgents AgentOperations(string checkout) {
        var root = Path.GetFullPath(path: checkout);
        var runs = ((AgentRunStore.Of(checkout: root) is { } store) ? new AgentRuns(clock: TimeProvider.System, store: store) : null);
        var unavailable = Refused(why: $"{root} {AgentRefusals.NoStore}");

        static OperatorAgentAnswer Refused(string why) => new(Data: null, Text: why);
        static OperatorAgentAnswer Receipt(AgentAnswer answer, bool message = false) {
            if (answer.Refused) { return Refused(why: answer.Refusal); }
            var receipt = AgentRunBrief.Receipt(message: message, status: answer.Status, tools: true);

            return new(Data: AgentJson.Element(receipt: receipt), Text: AgentText.Describe(receipt: receipt));
        }
        static bool Missing(AgentRuns runs, string? before) => ((before is not null) && (runs.Store.Run(id: before) is null));
        async Task<OperatorAgentAnswer> With(Func<AgentRuns, Task<OperatorAgentAnswer>> act) {
            if (runs is null) { return unavailable; }
            try {
                return await act(arg: runs).ConfigureAwait(continueOnCapturedContext: false);
            } catch (AgentStoreFormatException error) {
                return Refused(why: error.Message);
            }
        }

        return new OperatorAgents(
            Probe: (names, models, before, token) => With(act: async runs => {
                List<AgentCli> clis = [];

                if (Missing(before: before, runs: runs)) { return Refused(why: AgentRefusals.NoRun(id: before!)); }

                foreach (var name in names) {
                    if (AgentCli.Named(name: name) is not { } cli) { return Refused(why: AgentRefusals.UnknownCli(name: name)); }
                    if (!clis.Contains(item: cli)) { clis.Add(item: cli); }
                }
                var report = await AgentProbe.ReadAsync(before: before, cancellationToken: token, checkout: root, clis: ((clis.Count == 0) ? null : clis), models: models, runs: runs).ConfigureAwait(continueOnCapturedContext: false);

                return new OperatorAgentAnswer(Data: AgentJson.Element(report: report), Text: AgentText.Describe(report: report));
            }),
            Relay: (id, request, token) => With(act: async runs => {
                if (!AgentLegSpec.TryParseAll(legs: out var then, texts: request.Then, unknown: out var unknown)) { return Refused(why: $"then {unknown}: {AgentRefusals.UnknownCli(name: (unknown ?? string.Empty))}"); }
                return Receipt(answer: await runs.RelayAsync(cancellationToken: token, id: id, request: new AgentRelayRequest(
                    Cli: request.Cli, Cycle: request.Cycle, Effort: request.Effort, Extra: request.Args, Id: request.Name,
                    MaxLegs: request.MaxLegs, Model: request.Model, Note: request.Note, Then: then, TimeoutMinutes: request.TimeoutMinutes
                )).ConfigureAwait(continueOnCapturedContext: false));
            }),
            Schemas: new OperatorAgentSchemas(Probe: AgentJson.ProbeSchema, Receipt: AgentJson.ReceiptSchema, Stats: AgentJson.StatsSchema, Status: AgentJson.StatusSchema),
            Send: (id, prompt, minutes, goal, constraints, token) => With(act: async runs => Receipt(answer: await runs.SendAsync(cancellationToken: token, constraints: constraints, goal: goal, id: id, prompt: prompt, timeoutMinutes: minutes).ConfigureAwait(continueOnCapturedContext: false))),
            Start: (request, token) => With(act: async runs => {
                var worktree = Path.GetFullPath(basePath: root, path: (request.Worktree ?? "."));

                if (request.NewWorktree is { } name) {
                    if (runs.ValidateStart(cli: request.Cli, id: request.Name, prompt: request.Prompt) is { } refused) { return Refused(why: refused); }
                    var (created, refusal) = await AgentWorktree.CreateAsync(baseRef: request.Base, cancellationToken: token, checkout: root, name: name).ConfigureAwait(continueOnCapturedContext: false);

                    if (created is null) { return Refused(why: (refusal ?? $"the worktree {name} was not created.")); }
                    worktree = created;
                }
                return Receipt(answer: await runs.StartAsync(cancellationToken: token, request: new AgentStartRequest(
                    Cli: request.Cli, Effort: request.Effort, Extra: request.Args, Id: request.Name, Model: request.Model,
                    Constraints: request.Constraints, Obligations: request.Obligations, Prompt: request.Prompt, TimeoutMinutes: request.TimeoutMinutes, Worktree: worktree
                )).ConfigureAwait(continueOnCapturedContext: false));
            }),
            Stats: (listRuns, before, token) => With(act: async runs => {
                if (Missing(before: before, runs: runs)) { return Refused(why: AgentRefusals.NoRun(id: before!)); }
                var report = await runs.StatsAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
                var stats = (listRuns ? report.Page(before: before) : report.Summary());

                return new OperatorAgentAnswer(Data: AgentJson.Element(stats: stats), Text: AgentText.Describe(stats: stats));
            }),
            Status: (id, token) => With(act: async runs => ((await runs.StatusAsync(cancellationToken: token, id: id).ConfigureAwait(continueOnCapturedContext: false) is { } status)
                ? new OperatorAgentAnswer(Data: AgentJson.Element(status: status), Text: AgentText.Describe(status: status))
                : Refused(why: AgentRefusals.NoRun(id: id)))),
            Stop: (id, token) => With(act: async runs => Receipt(answer: await runs.StopAsync(cancellationToken: token, id: id).ConfigureAwait(continueOnCapturedContext: false))),
            WaitRelay: (id, token) => With(act: async runs => {
                var relay = await runs.WaitRelayAsync(cancellationToken: token, id: id).ConfigureAwait(continueOnCapturedContext: false);

                return new OperatorAgentAnswer(Data: AgentJson.Element(relay: relay), Text: AgentText.Describe(relay: relay));
            }),
            Wait: (id, timeout, token) => With(act: async runs => Receipt(answer: await runs.WaitAsync(cancellationToken: token, id: id, timeout: timeout).ConfigureAwait(continueOnCapturedContext: false), message: true))
        );
    }
    // Serves the operator tools for one checkout over this process's standard input and output.
    private static async Task<int> ServeAsync(Func<string, OperatorLanguage>? createLanguage, string? attachmentPath, string? checkoutPath, CancellationToken cancellationToken, TimeSpan? toolTimeout = null) {
        // A World the adapter starts boots from this checkout or one of its worktrees through the CLI's one World
        // launch: a windowed one holds the machine's shared GPU lease, the one `puck lease gpu` takes, and every start
        // waits for the host admission `puck lease` and the gate wait on.
        var checkout = (checkoutPath ?? RepositoryPaths.FindRoot());
        var launch = ((checkout is null) ? null : new OperatorWorldLaunch(Checkout: checkout, Start: StartWorldAsync));
        var language = ((checkout is null) ? null : createLanguage?.Invoke(arg: checkout));

        // Standard output is the protocol's alone: a stray write from any code the worker runs (a compile, a launch)
        // lands on standard error instead of corrupting a reply, unless the call bound a capture (CliConsole.Bind).
        CliConsole.Reserve(output: CliConsole.Error);

        // Worlds publish their capability files in the user's temporary directory, so following the newest World
        // is following that directory.
        await OperatorMcpServer
            .RunAsync(
            agents: ((checkout is null) ? null : AgentOperations(checkout: checkout)),
            language: language,
            advertiseLanguage: (checkout is not null),
            target: (((attachmentPath is null) || string.Equals(a: attachmentPath, b: Latest, comparisonType: StringComparison.OrdinalIgnoreCase))
                ? Path.GetTempPath()
                : attachmentPath),
            cancellationToken: cancellationToken,
            input: Console.OpenStandardInput(),
            launch: launch,
            output: Console.OpenStandardOutput(),
            toolTimeout: toolTimeout
        )
            .ConfigureAwait(continueOnCapturedContext: false);

        return CliExit.Success;
    }

    /// <summary>Selects and pins the active CLI build across tool calls in one MCP front session. Sources that do not
    /// build keep the serving build. A new session starts on the worktree's last build or the pinned launcher helper.
    /// The store records a failure its own sources caused, so a later call fails without building again.</summary>
    public sealed class FrontActivation(string checkout, Func<CliSources, CancellationToken, Task<BuildArtifact>>? resolve = null) : IDisposable {
        private BuildArtifact? m_selected;

        /// <summary>Resolves the current build for <see cref="OperatorMcpFront"/>, returning its entry assembly path.</summary>
        public async Task<string> ActivateAsync(CancellationToken cancellationToken) {
            var sources = await CliSources.ReadAsync(checkout: checkout, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            BuildArtifact next;

            try {
                next = await CliResolver.ResolveOrLastAsync(cancellationToken: cancellationToken, resolve: resolve, sources: sources, stale: ((m_selected is null) ? Stale(sources: sources) : null)).ConfigureAwait(continueOnCapturedContext: false);
            } catch (CliBuildFailedException error) when (((error.Key is not null) && (m_selected is null) && (CliResolver.PinRunningBuild() is { } helper))) {
                // No build of these tools has ever run here. The helper that accepted the session can also
                // serve its worker. Never remember that foreign key as a successful build of this worktree.
                Stale(sources: sources)(error, helper);
                next = helper;
            }

            m_selected?.Dispose();
            m_selected = next;
            return next.Path;
        }
        /// <summary>Releases the currently pinned build.</summary>
        public void Dispose() => m_selected?.Dispose();
    }

    /// <summary>Selects the checkout's engine for one language call, its last build while the engine's sources do not
    /// build. The caller releases the build once its worker has pinned itself.</summary>
    /// <param name="checkout">The checkout whose engine answers.</param>
    /// <param name="cancellationToken">Cancels the build and its waits.</param>
    /// <returns>The held build.</returns>
    public static async Task<BuildArtifact> SelectEngineAsync(string checkout, CancellationToken cancellationToken) {
        var sources = await CliSources.ReadAsync(cancellationToken: cancellationToken, checkout: checkout, engine: true).ConfigureAwait(continueOnCapturedContext: false);

        return await CliResolver.ResolveOrLastAsync(cancellationToken: cancellationToken, sources: sources, stale: Stale(sources: sources)).ConfigureAwait(continueOnCapturedContext: false);
    }

    private static Action<CliBuildFailedException, BuildArtifact> Stale(CliSources sources) => (error, last) =>
        Puck.Mcp.AdapterLog.Write(line: $"[mcp.worker] {sources.Checkout} does not build {sources.ProjectFile} ({error.FirstError}); serving fallback {last.Key}.");
    // The front gives one activation at a time its turn, connection included. Hold the selected build until its worker
    // has pinned itself, including the gap between choosing a version and starting the process.
    private static async Task<int> FrontAsync(string checkout, string? attachmentPath, CancellationToken cancellationToken, TimeSpan? toolTimeout = null) {
        using var activation = new FrontActivation(checkout: checkout);

        async Task<(string Assembly, IDisposable Pin)> EngineAsync(CancellationToken token) {
            var build = await SelectEngineAsync(cancellationToken: token, checkout: checkout).ConfigureAwait(continueOnCapturedContext: false);

            return (build.Path, build);
        }

        await OperatorMcpFront.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(),
            ["mcp", "worker", "--checkout", checkout, "--attach", (attachmentPath ?? Latest)],
            activation.ActivateAsync, cancellationToken, toolTimeout: toolTimeout, engine: EngineAsync).ConfigureAwait(continueOnCapturedContext: false);
        return CliExit.Success;
    }

    private const string Latest = "latest";

    // The seconds the launching client waits for one tool call, which its own configuration names beside its timeout.
    private static Option<int?> ToolTimeoutOption() => CliOptions.OptionalCount<int>(
        description: "Seconds the client waits for a tool call. The Operator answers pending with the operation id just before this limit. Omit to use the client's default.", maximum: int.MaxValue, minimum: 1,
        name: "--tool-timeout"
    );
    private static Command WaitCommand() {
        var record = new Argument<string>(name: "record") { Description = "The record path from a pending answer, or its operationId when sharing the Operator's temporary directory." };
        var command = new Command(description: "Wait for a local Operator operation to end and print its JSON answer.", name: "wait") { record };

        command.Detail(detail: """
            Use: puck mcp wait <record>
            Waits without a tool-call deadline. Interrupting this reader leaves the operation running.
            For a capture, imagePath names the recorded PNG. The owning Operator must stay open while the work runs.
            Exit codes: 0 completed, 1 the operation failed or needs attention, 2 no record.
            """);
        command.SetAction(action: async (parse, cancellationToken) => {
            var name = parse.GetRequiredValue(argument: record);

            if (await OperatorMcpServer.WaitForRecordAsync(cancellationToken: cancellationToken, record: name).ConfigureAwait(continueOnCapturedContext: false) is not { } data) {
                return CliExit.Refuse(verb: "mcp wait", what: name, why: "no operation record found. Use the absolute record path from the pending answer.");
            }
            Console.Out.WriteLine(value: data.GetRawText());
            if (data.TryGetProperty(propertyName: "relay", value: out var relay)) { return relay.GetProperty(propertyName: "exitCode").GetInt32(); }
            return ((data.TryGetProperty(propertyName: "isError", value: out var error) && error.GetBoolean()) ? CliExit.Failed : CliExit.Success);
        });
        return command;
    }
    private static Command Mode(bool worker, Func<string, OperatorLanguage>? language) {
        var attach = new Option<string?>("--attach") {
            Description = $"The attachment file printed by `world.control start` in a running World's console, or `{Latest}` (the default) to follow the newest running World across restarts. Each tool call attaches on demand, so the adapter may start before any World.",
        };
        var checkout = new Option<string?>("--checkout") { Description = "The checkout whose Worlds, sources and tests the tools serve; defaults to the one the working directory is in." };
        var toolTimeout = (worker ? null : ToolTimeoutOption());
        var command = new Command(description: (worker
            ? "Serve one build behind a persistent operator front."
            : "Serve the operator tools to an MCP client over standard input and output, attached to a running World."), name: (worker ? "worker" : "operator")) { attach, checkout };

        if (toolTimeout is not null) { command.Options.Add(item: toolTimeout); }
        command.Hidden = worker;
        command.Detail(detail: """
            MCP 2026-07-28; the initialize handshake of earlier revisions is answered too. Standard output carries the
            protocol alone. In a checkout the operator follows the same builds as puck on PATH. Earlier workers
            keep serving their Worlds and pending starts until those end.
            Exit codes: 0 the client closed the session; 2 the session could not be served (named in the adapter log).
            """);
        command.SetAction(action: (parse, cancellationToken) => HostAsync(cancellationToken: cancellationToken, serve: token => {
            var clientTimeout = (((toolTimeout is not null) && (parse.GetValue(option: toolTimeout) is { } seconds)) ? TimeSpan.FromSeconds(value: seconds) : (TimeSpan?)null);
            var root = SourceTreeStamp.CheckoutAbove(start: (parse.GetValue(option: checkout) ?? Environment.CurrentDirectory));
            var attachment = parse.GetValue(option: attach);

            if (root is not null) {
                Puck.Mcp.AdapterLog.Configure(installRoot: Path.Combine(path1: root, path2: ".claude"));
                if (!worker) { return FrontAsync(attachmentPath: attachment, cancellationToken: token, checkout: root, toolTimeout: clientTimeout); }
            }
            return ServeAsync(createLanguage: language, attachmentPath: attachment, cancellationToken: token, checkoutPath: (root ?? parse.GetValue(option: checkout)), toolTimeout: clientTimeout);
        }));
        return command;
    }

    public static Command Create(Func<string, OperatorLanguage>? language) => new(
        description: "Serve the Puck operator tools to an MCP client over stdio from this checkout.",
        name: "mcp"
    ) {
        Mode(language: language, worker: false),
        WaitCommand(),
        Mode(language: language, worker: true),
    };
}
