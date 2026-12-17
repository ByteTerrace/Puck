using System.CommandLine;
using Puck.Cli.Agents;
using Puck.Mcp;

namespace Puck.Cli.Mcp;

// The `puck mcp` verb: serves the Puck operator tools to an MCP client over stdio from a checkout. `operator` is what a
// client launches; `install` activates a completed local build into a launcher install root; `worker` is the backend the
// installed stub starts behind a persistent `operator` front. The hosted, OAuth-protected remote MCP is the silo's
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
                Environment = new Dictionary<string, string?>(collection: (world.Environment ?? new Dictionary<string, string>()).Select(selector: static variable => KeyValuePair.Create(key: variable.Key, value: (string?)variable.Value)), comparer: StringComparer.Ordinal) { ["TEMP"] = world.TemporaryDirectory, ["TMP"] = world.TemporaryDirectory, ["TMPDIR"] = world.TemporaryDirectory },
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
    // The standard library's declarations, indexed once per change to its sources: the newest write time and the file
    // count stand for the tree, so an edit, an added file or a deleted one indexes it again.
    private static (DateTime Newest, int Files, IReadOnlyList<Puck.Transpiler.Modules.DocumentDeclaration> Declarations, IReadOnlyList<string> Unparsed)? HeldLibrary;
    private static readonly Lock LibraryGate = new();

    // One puck_library search over the checkout's standard library.
    private static OperatorLibraryAnswer SearchLibrary(string checkout, string query, int limit) {
        var directory = Path.Combine(path1: checkout, path2: "worlds", path3: "standard");
        var files = new DirectoryInfo(path: directory).EnumerateFiles(searchPattern: "*.puck", searchOption: SearchOption.AllDirectories).ToArray();
        var newest = ((files.Length == 0) ? DateTime.MinValue : files.Max(selector: static file => file.LastWriteTimeUtc));
        IReadOnlyList<Puck.Transpiler.Modules.DocumentDeclaration> declarations;
        IReadOnlyList<string> unparsed;

        lock (LibraryGate) {
            if ((HeldLibrary is not { } held) || (held.Newest != newest) || (held.Files != files.Length)) {
                var (indexed, failed) = (Puck.Cli.Library.LibraryCommand.Index(directory: directory) ?? ([], [directory]));

                HeldLibrary = (newest, files.Length, indexed, failed);
            }
            (declarations, unparsed) = (HeldLibrary.Value.Declarations, HeldLibrary.Value.Unparsed);
        }
        var terms = query.Split(separator: ' ', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        return new OperatorLibraryAnswer(
            Matches: [.. Puck.Transpiler.Modules.DocumentDeclarations.Search(declarations: declarations, limit: limit, terms: terms).Select(selector: static match => new OperatorLibraryMatch(
                Kind: match.Kind, Line: match.Span.Line, Path: match.Path, Signature: match.Signature, Summary: match.Summary))],
            Searched: declarations.Count,
            Unparsed: [.. unparsed.Select(selector: static path => Puck.Abstractions.PuckPaths.Slashed(path: path))]
        );
    }
    // One puck_test run: the request's test worlds, inside the adapter's checkout, run by the verb in fresh workers as the
    // CLI runs them, with what the verb printed captured for this call alone.
    private static OperatorTestAnswer RunTest(string checkout, OperatorTestRequest request) {
        var root = Path.GetFullPath(path: checkout);
        var path = Path.GetFullPath(path: (Path.IsPathFullyQualified(path: request.Source) ? request.Source : Path.Combine(path1: root, path2: request.Source)));
        var slashed = Puck.Abstractions.PuckPaths.Slashed(path: path);

        if (!File.Exists(path: path) && !Directory.Exists(path: path)) {
            return new OperatorTestAnswer(ExitCode: 2, Refusal: $"no test world or directory at {slashed}", Transcript: string.Empty);
        }
        // The verb builds the World of the checkout it runs in, so a test world in another checkout (a worktree nested
        // under this one included) would run against code that is not its own.
        var owner = RepositoryPaths.FindRootAbove(start: (Directory.Exists(path: path) ? path : Path.GetDirectoryName(path: path)!));

        if ((owner is null) || !Puck.Abstractions.PuckPaths.Comparer.Equals(x: Path.GetFullPath(path: owner), y: root) ||
            !CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repository) ||
            !Puck.Abstractions.PuckPaths.Comparer.Equals(x: Path.GetFullPath(path: repository), y: root)) {
            return new OperatorTestAnswer(ExitCode: 2, Refusal: $"{slashed} is outside the adapter's checkout {Puck.Abstractions.PuckPaths.Slashed(path: root)}; another worktree runs its tests with its own CLI (puck test)", Transcript: string.Empty);
        }
        var transcript = new StringWriter();
        int exit;

        var captured = TextWriter.Synchronized(writer: transcript);

        using (CliConsole.Bind(error: captured, output: captured)) {
            try {
                exit = Puck.Cli.Test.TestCommand.Run(filters: request.Filters, jobs: request.Jobs, paths: [path], reproduce: request.Reproduce);
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)) {
                Console.Error.WriteLine(value: $"ERROR: {exception.Message}");
                exit = 2;
            }
        }
        return new OperatorTestAnswer(ExitCode: exit, Refusal: null, Transcript: transcript.ToString());
    }

    // The worker's standard output and error. Standard output is the protocol's alone, so a stray write from any code a
    // call runs lands on standard error; a call that opens a capture (puck_test) receives what its own flow writes, on
    // either stream, and nothing another call writes meanwhile.
    // One puck_compile check: the source resolved against the adapter's checkout, compiled and validated as
    // every `puck compile` does, its findings located for the caller.
    private static OperatorCompileAnswer CheckSource(string checkout, string source, bool validate) {
        var path = Path.GetFullPath(path: (Path.IsPathFullyQualified(path: source) ? source : Path.Combine(path1: checkout, path2: source)));

        if (!File.Exists(path: path)) {
            return new OperatorCompileAnswer(Diagnostics: [], Documents: [], EvaluationWork: 0, Refusal: $"no source at {Puck.Abstractions.PuckPaths.Slashed(path: path)}", Success: false);
        }

        var check = Puck.Cli.Transpiler.CompileCommand.CheckWorldSource(sourcePath: path, validate: validate);

        return new OperatorCompileAnswer(
            Diagnostics: [.. check.Diagnostics.Select(selector: finding => new OperatorDiagnostic(
                Code: finding.Code,
                Column: finding.Span.Column,
                Line: finding.Span.Line,
                Message: finding.Message,
                Path: Puck.Abstractions.PuckPaths.Slashed(path: (finding.SourcePath ?? path)),
                Severity: finding.Severity switch {
                    Puck.Transpiler.Diagnostics.DiagnosticSeverity.Error => "error",
                    Puck.Transpiler.Diagnostics.DiagnosticSeverity.Warning => "warning",
                    _ => "info",
                }
            ))],
            Documents: check.Documents,
            EvaluationWork: check.EvaluationWork,
            Refusal: check.Refusal,
            Success: check.Success
        );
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
        } catch (Exception error) when (!stop.IsCancellationRequested && (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or System.Net.Sockets.SocketException or System.Text.Json.JsonException or OperationCanceledException or ArgumentException or InvalidOperationException)) {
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
        static OperatorAgentAnswer Answer(AgentAnswer answer) => (answer.Refused ? Refused(why: answer.Refusal) : new(Data: AgentJson.Element(status: answer.Status), Text: AgentText.Describe(status: answer.Status)));
        Task<OperatorAgentAnswer> With(Func<AgentRuns, Task<OperatorAgentAnswer>> act) => ((runs is null) ? Task.FromResult(result: unavailable) : act(arg: runs));

        return new OperatorAgents(
            Probe: (names, token) => With(act: async runs => {
                List<AgentCli> clis = [];

                foreach (var name in names) {
                    if (AgentCli.Named(name: name) is not { } cli) { return Refused(why: AgentRefusals.UnknownCli(name: name)); }
                    if (!clis.Contains(item: cli)) { clis.Add(item: cli); }
                }
                var report = await AgentProbe.ReadAsync(cancellationToken: token, checkout: root, clis: ((clis.Count == 0) ? null : clis), includeAllRuns: true, runs: runs).ConfigureAwait(continueOnCapturedContext: false);

                return new OperatorAgentAnswer(Data: AgentJson.Element(report: report), Text: AgentText.Describe(report: report));
            }),
            Relay: (id, request, token) => With(act: async runs => {
                if (!AgentLegSpec.TryParseAll(legs: out var then, texts: request.Then, unknown: out var unknown)) { return Refused(why: $"then {unknown}: {AgentRefusals.UnknownCli(name: (unknown ?? string.Empty))}"); }
                return Answer(answer: await runs.RelayAsync(cancellationToken: token, id: id, request: new AgentRelayRequest(
                    Cli: request.Cli, Cycle: request.Cycle, Effort: request.Effort, Extra: request.Args, Id: request.Name,
                    MaxLegs: request.MaxLegs, Model: request.Model, Note: request.Note, Then: then, TimeoutMinutes: request.TimeoutMinutes
                )).ConfigureAwait(continueOnCapturedContext: false));
            }),
            Schemas: new OperatorAgentSchemas(Probe: AgentJson.ProbeSchema, Stats: AgentJson.StatsSchema, Status: AgentJson.StatusSchema),
            Send: (id, prompt, minutes, token) => With(act: async runs => Answer(answer: await runs.SendAsync(cancellationToken: token, id: id, prompt: prompt, timeoutMinutes: minutes).ConfigureAwait(continueOnCapturedContext: false))),
            Start: (request, token) => With(act: async runs => {
                var worktree = Path.GetFullPath(basePath: root, path: (request.Worktree ?? "."));

                if (request.NewWorktree is { } name) {
                    if (runs.ValidateStart(cli: request.Cli, id: request.Name, prompt: request.Prompt) is { } refused) { return Refused(why: refused); }
                    var (created, refusal) = await AgentWorktree.CreateAsync(baseRef: request.Base, cancellationToken: token, checkout: root, name: name).ConfigureAwait(continueOnCapturedContext: false);

                    if (created is null) { return Refused(why: (refusal ?? $"the worktree {name} was not created.")); }
                    worktree = created;
                }
                return Answer(answer: await runs.StartAsync(cancellationToken: token, request: new AgentStartRequest(
                    Cli: request.Cli, Effort: request.Effort, Extra: request.Args, Id: request.Name, Model: request.Model,
                    Prompt: request.Prompt, TimeoutMinutes: request.TimeoutMinutes, Worktree: worktree
                )).ConfigureAwait(continueOnCapturedContext: false));
            }),
            Stats: token => With(act: async runs => {
                var report = await runs.StatsAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);

                return new OperatorAgentAnswer(Data: AgentJson.Element(report: report), Text: AgentText.Describe(report: report, runs: false));
            }),
            Status: (id, token) => With(act: async runs => ((await runs.StatusAsync(cancellationToken: token, id: id).ConfigureAwait(continueOnCapturedContext: false) is { } status)
                ? Answer(answer: AgentAnswer.Of(status: status))
                : Refused(why: AgentRefusals.NoRun(id: id)))),
            Stop: (id, token) => With(act: async runs => Answer(answer: await runs.StopAsync(cancellationToken: token, id: id).ConfigureAwait(continueOnCapturedContext: false))),
            WaitRelay: (id, token) => With(act: async runs => {
                var relay = await runs.WaitRelayAsync(cancellationToken: token, id: id).ConfigureAwait(continueOnCapturedContext: false);
                return new OperatorAgentAnswer(Data: AgentJson.Element(relay: relay), Text: AgentText.Describe(relay: relay));
            }),
            Wait: (id, timeout, token) => With(act: async runs => Answer(answer: await runs.WaitAsync(cancellationToken: token, id: id, timeout: timeout).ConfigureAwait(continueOnCapturedContext: false)))
        );
    }

    // Serves the operator tools for one checkout over this process's standard input and output.
    private static async Task<int> ServeAsync(string? attachmentPath, string? checkoutPath, CancellationToken cancellationToken, TimeSpan? toolTimeout = null) {
        // An MCP client launches the installed tool, which can lag the checkout it serves; the warning reaches the
        // client's server log before the first call does.
        if (await CliRevision.StaleWarningAsync(
            built: CliRevision.Built,
            cancellationToken: cancellationToken
        ).ConfigureAwait(continueOnCapturedContext: false) is { } warning) {
            Puck.Mcp.AdapterLog.Write(line: warning);
        }

        // A World the adapter starts boots from this checkout or one of its worktrees through the CLI's one World
        // launch: a windowed one holds the machine's shared GPU lease, the one `puck lease gpu` takes, and every start
        // waits for the host admission `puck lease` and the gate wait on.
        var checkout = (checkoutPath ?? RepositoryPaths.FindRoot());
        var launch = ((checkout is null) ? null : new OperatorWorldLaunch(Checkout: checkout, Start: StartWorldAsync));
        // puck_compile and puck_library run this process's compiler, whose one compile session stays warm across calls.
        // puck_test runs each batch in a fresh worker, as the CLI does.
        var language = ((checkout is null) ? null : new OperatorLanguage(
            Check: (source, validate) => CheckSource(checkout: checkout, source: source, validate: validate),
            Search: (query, limit) => SearchLibrary(checkout: checkout, limit: limit, query: query),
            Test: request => RunTest(checkout: checkout, request: request)
        ));

        // Standard output is the protocol's alone: a stray write from any code the worker runs (a compile, a launch)
        // lands on standard error instead of corrupting a reply, unless the call bound a capture (CliConsole.Bind).
        CliConsole.Reserve(output: CliConsole.Error);

        // Worlds publish their capability files in the user's temporary directory, so following the newest World
        // is following that directory.
        await OperatorMcpServer
            .RunAsync(
            agents: ((checkout is null) ? null : AgentOperations(checkout: checkout)),
            language: language,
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
    // The persistent front an installed stub runs: it follows completed builds and starts one owned worker per activated
    // version through the stub, so a rebuild never ends the client's session.
    private static async Task<int> FrontAsync(string installRoot, string buildSource, string? attachmentPath, string? checkoutPath, CancellationToken cancellationToken, TimeSpan? toolTimeout) {
        // The stub counts each launch of a pending version; a front that started proves it as a worker does, or a
        // client's probe-and-reconnect reaches the attempt ceiling and rolls a good build back.
        await LocalAdapterInstall.HealthyAsync(install: installRoot, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        await OperatorMcpFront.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(),
            Path.Combine(path1: installRoot, path2: Puck.Confinement.InstallLayout.ExecutableFileName(name: "Puck.Launcher.Stub")),
            LocalAdapterInstall.WorkerArguments(attach: (attachmentPath ?? Latest), build: buildSource, checkout: (checkoutPath ?? RepositoryPaths.FindRoot()!), install: installRoot),
            LocalAdapterInstall.Follow(build: buildSource, install: installRoot), cancellationToken, toolTimeout).ConfigureAwait(continueOnCapturedContext: false);

        return CliExit.Success;
    }

    private const string Latest = "latest";

    private static Option<string?> AttachOption() => new(name: "--attach") {
        Description = $"The attachment file printed by `world.control start` in a running World's console, or `{Latest}` (the default) to follow the newest running World across restarts. Each tool call attaches on demand, so the adapter may start before any World.",
    };
    private static Option<string?> CheckoutOption() => new(name: "--checkout") { Description = "The checkout whose Worlds, sources and tests the tools serve; defaults to the one the working directory is in." };
    private static Option<string> InstallRootOption(bool hidden) => new(name: "--install-root") { Description = "The launcher install root the local development channel activates builds into.", Hidden = hidden, Required = !hidden };
    private static Option<string> BuildSourceOption(bool hidden) => new(name: "--build-source") { Description = "The completed local CLI build the development channel tracks.", Hidden = hidden, Required = !hidden };

    // The seconds the launching client waits for one tool call, which its own configuration names beside its timeout.
    private static Option<int?> ToolTimeoutOption() => CliOptions.OptionalCount<int>(
        name: "--tool-timeout", minimum: 1, maximum: int.MaxValue,
        description: "Seconds the client waits for a tool call. The Operator answers pending with the operation id just before this limit. Omit to use the client's default."
    );

    private static Command OperatorCommand() {
        var attach = AttachOption();
        var checkout = CheckoutOption();
        var toolTimeout = ToolTimeoutOption();
        // The installed launcher's plumbing: with both, this process is the persistent front of an installed session.
        var installRoot = InstallRootOption(hidden: true);
        var buildSource = BuildSourceOption(hidden: true);
        var command = new Command(name: "operator", description: "Serve the operator tools to an MCP client over standard input and output, attached to a running World.") { attach, checkout, toolTimeout, installRoot, buildSource };

        command.Detail(detail: """
            MCP 2026-07-28; the initialize handshake of earlier revisions is answered too. Standard output carries the
            protocol alone; anything else the tools write goes to standard error and the adapter log. A client launches it
            through build/mcp/puck-mcp.ps1, which activates the checkout's build into a local install and runs this verb
            behind the installed stub, so a rebuild reaches the session without ending it.

            Exit codes: 0 the client closed the session; 2 the session could not be served (named in the adapter log).
            """);
        command.Validators.Add(item: result => {
            if ((result.GetResult(option: installRoot) is { Implicit: false }) != (result.GetResult(option: buildSource) is { Implicit: false })) {
                result.AddError(errorMessage: "--install-root and --build-source are paired.");
            }
        });
        command.SetAction(action: (parse, cancellationToken) => HostAsync(cancellationToken: cancellationToken, serve: token => {
            var clientTimeout = ((parse.GetValue(option: toolTimeout) is { } seconds) ? TimeSpan.FromSeconds(value: seconds) : (TimeSpan?)null);

            if ((parse.GetValue(option: installRoot) is { } install) && (parse.GetValue(option: buildSource) is { } build)) {
                // The front, every worker and each build's activation share the install root's adapter log.
                Puck.Mcp.AdapterLog.Configure(installRoot: install);

                return FrontAsync(attachmentPath: parse.GetValue(option: attach), buildSource: build, cancellationToken: token, checkoutPath: parse.GetValue(option: checkout), installRoot: install, toolTimeout: clientTimeout);
            }
            return ServeAsync(attachmentPath: parse.GetValue(option: attach), cancellationToken: token, checkoutPath: parse.GetValue(option: checkout), toolTimeout: clientTimeout);
        }));
        return command;
    }
    private static Command InstallCommand() {
        var installRoot = InstallRootOption(hidden: false);
        var buildSource = BuildSourceOption(hidden: false);
        var command = new Command(name: "install", description: "Stage and activate a completed local CLI build into a launcher install root, and print the activated version.") { installRoot, buildSource };

        command.Detail(detail: """
            The build activates itself: it installs the application stub it carries and that stub's configuration, then
            publishes, verifies, stages and activates through the launcher release chain. A running operator front runs
            each completed build's own install this way, so the install root is only ever written by the build being
            activated. The activated version is the one line of standard output.

            Exit codes: 0 activated, or kept the installed version a refused build would have replaced; 2 the build or
            the install root cannot be read or written.
            """);
        command.SetAction(action: (parse, cancellationToken) => HostAsync(cancellationToken: cancellationToken, serve: async token => {
            var install = parse.GetRequiredValue(option: installRoot);

            Puck.Mcp.AdapterLog.Configure(installRoot: install);
            Console.Out.WriteLine(value: await LocalAdapterInstall.ActivateAsync(build: parse.GetRequiredValue(option: buildSource), install: install, token: token).ConfigureAwait(continueOnCapturedContext: false));

            return CliExit.Success;
        }));
        return command;
    }
    private static Command WaitCommand() {
        var record = new Argument<string>(name: "record") { Description = "The record path from a pending answer, or its operationId when sharing the Operator's temporary directory." };
        var command = new Command(name: "wait", description: "Wait for a local Operator operation to end and print its JSON answer.") { record };

        command.Detail(detail: """
            Use: puck mcp wait <record>
            Waits without a tool-call deadline. Interrupting this reader leaves the operation running.
            For a capture, imagePath names the recorded PNG. The owning Operator must stay open while the work runs.
            Exit codes: 0 completed, 1 the operation failed or needs attention, 2 no record.
            """);
        command.SetAction(action: async (parse, cancellationToken) => {
            var name = parse.GetRequiredValue(argument: record);
            if (await OperatorMcpServer.WaitForRecordAsync(record: name, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false) is not { } data) {
                return CliExit.Refuse(verb: "mcp wait", what: name, why: "no operation record found. Use the absolute record path from the pending answer.");
            }
            Console.Out.WriteLine(value: data.GetRawText());
            if (data.TryGetProperty(propertyName: "relay", value: out var relay)) { return relay.GetProperty(propertyName: "exitCode").GetInt32(); }
            return (data.TryGetProperty(propertyName: "isError", value: out var error) && error.GetBoolean()) ? CliExit.Failed : CliExit.Success;
        });
        return command;
    }
    private static Command WorkerCommand() {
        var attach = AttachOption();
        var checkout = CheckoutOption();
        var installRoot = InstallRootOption(hidden: false);
        var buildSource = BuildSourceOption(hidden: false);
        var command = new Command(name: "worker", description: "Serve one installed build behind a persistent operator front; the installed stub starts it.") { attach, checkout, installRoot, buildSource };

        command.Hidden = true;
        command.Detail(detail: "Exit codes: 0 the front closed the session; 2 the session could not be served (named in the adapter log).");
        command.SetAction(action: (parse, cancellationToken) => HostAsync(cancellationToken: cancellationToken, serve: async token => {
            var install = parse.GetRequiredValue(option: installRoot);

            Puck.Mcp.AdapterLog.Configure(installRoot: install);
            await LocalAdapterInstall.HealthyAsync(install: install, cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);

            return await ServeAsync(attachmentPath: parse.GetValue(option: attach), cancellationToken: token, checkoutPath: parse.GetValue(option: checkout)).ConfigureAwait(continueOnCapturedContext: false);
        }));
        return command;
    }

    public static Command Create() => new(
        description: "Serve the Puck operator tools to an MCP client over stdio from this checkout.",
        name: "mcp"
    ) {
        InstallCommand(),
        OperatorCommand(),
        WaitCommand(),
        WorkerCommand(),
    };
}
