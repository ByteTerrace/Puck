using System.CommandLine;
using Puck.Mcp;

namespace Puck.Cli.Mcp;

// The `puck mcp` verb: two exclusive hosting shapes, one process each — a local stdio operator attachment, or the
// OAuth-protected HTTP extension composed over an owned World silo. The command validator is what guarantees a
// complete pair reaches RunAsync, so the branch there reads a non-null path without re-checking its partner.
public static class McpCommand {
    // Starts one World through the CLI's one World launch (WorldLaunch). The build comes from the same content-keyed
    // store `puck test` and `puck canary` use: an unchanged source state reuses its build, a changed one is built once (into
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
                    wait: world.Wait
                ).ConfigureAwait(continueOnCapturedContext: false);

                var settled = await Puck.Cli.Host.HostQuiet.SettleAsync(cancellationToken: cancellationToken, clock: TimeProvider.System, progress: Console.Error, settle: MeasureSettle, timeout: (world.Wait + MeasureSettle)).ConfigureAwait(continueOnCapturedContext: false);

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
            // A start waits its turn for the GPU lease and the host's headroom until its own timeout: the deadline token
            // ends the wait, and the bound only keeps a wait from ending before it.
            launch = await WorldLaunch.AdmitAsync(cancellationToken: cancellationToken, request: new WorldLaunchRequest(Artifact: build.Path, Step: "puck_world_start") {
                AdmissionWait = world.Wait,
                Arguments = [
                    "--control",
                    .. (world.Paused ? ["--paused"] : Array.Empty<string>()),
                    .. (world.Lockstep ? ["--lockstep"] : Array.Empty<string>()),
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
        } catch (HostAdmissionRefusedException exception) {
            reservation?.Dispose();
            build.Dispose();

            return new OperatorWorldStart(Build: null, Lease: null, Process: null, Refusal: ((exception.Reason is { } never)
                ? $"Refused: {never}, so no World was started; no wait would admit it."
                : $"Refused: the host had no memory, commit or disk headroom{(world.Windowed ? " (or its GPU stayed busy)" : string.Empty)} for the whole of the start's {world.Wait.TotalSeconds:0}-second timeout, so no World was started. Retry the start when `puck host load` reports CAPACITY."));
        } catch {
            reservation?.Dispose();
            build.Dispose();

            throw;
        }

        try {
            var process = launch.StartRedirected(gpu: out var gpu, readiness: out var readiness);

            return new OperatorWorldStart(Build: build.Path, Lease: new Leases(build: build, gpu: gpu, reservation: reservation), Process: process, Refusal: null) { Observe = readiness.Observe, Settle = () => Puck.Cli.Host.HostStartTracker.Session.Finish(process: process, readiness: readiness) };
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
    private static (DateTime Newest, int Files, IReadOnlyList<Puck.Transpiler.Modules.DocumentDeclaration> Declarations)? HeldLibrary;
    private static readonly Lock LibraryGate = new();

    // One puck_library search over the checkout's standard library.
    private static OperatorLibraryAnswer SearchLibrary(string checkout, string query, int limit) {
        var directory = Path.Combine(path1: checkout, path2: "worlds", path3: "standard");
        var files = new DirectoryInfo(path: directory).EnumerateFiles(searchPattern: "*.puck", searchOption: SearchOption.AllDirectories).ToArray();
        var newest = ((files.Length == 0) ? DateTime.MinValue : files.Max(selector: static file => file.LastWriteTimeUtc));
        IReadOnlyList<Puck.Transpiler.Modules.DocumentDeclaration> declarations;

        lock (LibraryGate) {
            if ((HeldLibrary is not { } held) || (held.Newest != newest) || (held.Files != files.Length)) {
                HeldLibrary = (newest, files.Length, Puck.Cli.Library.LibraryCommand.Index(directory: directory).Declarations);
            }
            declarations = HeldLibrary.Value.Declarations;
        }
        var terms = query.Split(separator: ' ', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        return new OperatorLibraryAnswer(
            Matches: [.. Puck.Transpiler.Modules.DocumentDeclarations.Search(declarations: declarations, limit: limit, terms: terms).Select(selector: static match => new OperatorLibraryMatch(
                Kind: match.Kind, Line: match.Span.Line, Path: match.Path, Signature: match.Signature, Summary: match.Summary))],
            Searched: declarations.Count
        );
    }
    // One puck_test run: the request's test worlds, inside the adapter's checkout, run by the verb on the adapter's held
    // workers, with what the verb printed captured for this call alone.
    private static OperatorTestAnswer RunTest(string checkout, Puck.Cli.Test.TestWorkers workers, OperatorTestRequest request) {
        var root = Path.GetFullPath(path: checkout);
        var path = Path.GetFullPath(path: (Path.IsPathFullyQualified(path: request.Source) ? request.Source : Path.Combine(path1: root, path2: request.Source)));
        var slashed = Puck.Abstractions.PuckPaths.Slashed(path: path);

        if (!File.Exists(path: path) && !Directory.Exists(path: path)) {
            return new OperatorTestAnswer(ExitCode: 2, Refusal: $"no test world or directory at {slashed}", Transcript: string.Empty, WarmWorkers: 0);
        }
        // The verb builds the World of the checkout it runs in, so a test world in another checkout (a worktree nested
        // under this one included) would run against code that is not its own.
        var owner = RepositoryPaths.FindRootAbove(start: (Directory.Exists(path: path) ? path : Path.GetDirectoryName(path: path)!));

        if ((owner is null) || !Puck.Abstractions.PuckPaths.Comparer.Equals(x: Path.GetFullPath(path: owner), y: root) ||
            !CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repository) ||
            !Puck.Abstractions.PuckPaths.Comparer.Equals(x: Path.GetFullPath(path: repository), y: root)) {
            return new OperatorTestAnswer(ExitCode: 2, Refusal: $"{slashed} is outside the adapter's checkout {Puck.Abstractions.PuckPaths.Slashed(path: root)}; another worktree runs its tests with its own CLI (puck test)", Transcript: string.Empty, WarmWorkers: 0);
        }
        var warm = workers.Idle;
        var transcript = new StringWriter();
        int exit;

        using (RoutedConsole.Capture(into: TextWriter.Synchronized(writer: transcript))) {
            try {
                exit = Puck.Cli.Test.TestCommand.Run(filters: request.Filters, jobs: request.Jobs, path: path, reproduce: request.Reproduce, runner: workers);
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)) {
                Console.Error.WriteLine(value: $"ERROR: {exception.Message}");
                exit = 2;
            }
        }
        return new OperatorTestAnswer(ExitCode: exit, Refusal: null, Transcript: transcript.ToString(), WarmWorkers: warm);
    }

    // The worker's standard output and error. Standard output is the protocol's alone, so a stray write from any code a
    // call runs lands on standard error; a call that opens a capture (puck_test) receives what its own flow writes, on
    // either stream, and nothing another call writes meanwhile.
    private sealed class RoutedConsole(TextWriter fallback) : TextWriter {
        private static readonly AsyncLocal<TextWriter?> Open = new();

        public override System.Text.Encoding Encoding => fallback.Encoding;
        private TextWriter Target => (Open.Value ?? fallback);

        public override void Write(char value) => Target.Write(value: value);
        public override void Write(string? value) => Target.Write(value: value);
        public override void Write(char[] buffer, int index, int count) => Target.Write(buffer: buffer, index: index, count: count);
        public override void WriteLine(string? value) => Target.WriteLine(value: value);
        public override void Flush() => Target.Flush();

        // Sends what this flow writes to the capture until the scope ends.
        public static IDisposable Capture(TextWriter into) {
            var previous = Open.Value;

            Open.Value = into;
            return new Scope(restore: () => Open.Value = previous);
        }

        private sealed class Scope(Action restore) : IDisposable {
            public void Dispose() => restore();
        }
    }

    // One puck_compile check: the source resolved against the adapter's checkout, compiled and validated as
    // `puck compile --validate` does, its findings located for the caller.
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
    private static async Task<int> RunAsync(string? attachmentPath, string? configurationPath, string? siloPath, string? installRoot, string? buildSource, string? checkoutPath, bool worker, bool prepareInstall, CancellationToken cancellationToken) {
        // The root already turns Ctrl+C and SIGTERM into this token with no deadline; this handler adds Ctrl+Break,
        // so every console interrupt is a graceful drain rather than a tear-down mid-session.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token: cancellationToken);
        ConsoleCancelEventHandler cancel = (_, eventArgs) => {
            eventArgs.Cancel = true;

            stop.Cancel();
        };

        Console.CancelKeyPress += cancel;

        try {
            if ((installRoot is not null) && (buildSource is not null)) {
                // The front, every worker and each build's activation share the install root's adapter log.
                Puck.Mcp.AdapterLog.Configure(installRoot: installRoot);
                if (prepareInstall) {
                    // The activated version is this verb's one line of standard output: a following front reads it.
                    Console.Out.WriteLine(value: await LocalAdapterInstall.ActivateAsync(build: buildSource, install: installRoot, token: stop.Token).ConfigureAwait(continueOnCapturedContext: false));
                    return 0;
                }
                if (!worker) {
                    // The stub counts each launch of a pending version; a front that started proves it as a worker
                    // does, or a client's probe-and-reconnect reaches the attempt ceiling and rolls a good build back.
                    await LocalAdapterInstall.HealthyAsync(install: installRoot, cancellationToken: stop.Token).ConfigureAwait(continueOnCapturedContext: false);
                    await OperatorMcpFront.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(),
                        Path.Combine(path1: installRoot, path2: Puck.Confinement.InstallLayout.ExecutableFileName(name: "Puck.Launcher.Stub")),
                        ["mcp", "--profile", "operator", "--worker", "--install-root", installRoot, "--build-source", buildSource,
                            "--checkout", (checkoutPath ?? RepositoryPaths.FindRoot()!), "--attach", (attachmentPath ?? "latest")],
                        LocalAdapterInstall.Follow(build: buildSource, install: installRoot), stop.Token).ConfigureAwait(continueOnCapturedContext: false);
                    return 0;
                }
                await LocalAdapterInstall.HealthyAsync(install: installRoot, cancellationToken: stop.Token).ConfigureAwait(continueOnCapturedContext: false);
            }
            if (siloPath is not null) {
                return await Puck.World.Silo.WorldSiloApplication
                    .RunAsync(
                    args: ["--silo", siloPath, "--mcp", configurationPath!],
                    cancellationToken: stop.Token
                )
                    .ConfigureAwait(continueOnCapturedContext: false);
            }

            // An MCP client launches the installed tool, which can lag the checkout it serves; the warning reaches the
            // client's server log before the first call does.
            if (await CliRevision.StaleWarningAsync(
                built: CliRevision.Built,
                cancellationToken: stop.Token
            ).ConfigureAwait(continueOnCapturedContext: false) is { } warning) {
                Puck.Mcp.AdapterLog.Write(line: warning);
            }

            // A World the adapter starts boots from this checkout or one of its worktrees through the CLI's one World
            // launch: a windowed one holds the machine's shared GPU lease, the one `puck lease gpu` takes, and every start
            // waits for the host admission `puck lease` and the gate wait on.
            var checkout = (checkoutPath ?? RepositoryPaths.FindRoot());
            var launch = ((checkout is null) ? null : new OperatorWorldLaunch(Checkout: checkout, Start: StartWorldAsync));
            // puck_compile and puck_library run this process's compiler, whose one compile session stays warm across calls.
            // puck_test starts fresh workers for each run, as the CLI does: a worker kept between runs is not yet visible
            // to other processes' admission, and its build can be released while it still runs.
            var testWorkers = Puck.Cli.Test.TestWorkers.OneShot;
            var language = ((checkout is null) ? null : new OperatorLanguage(
                Check: (source, validate) => CheckSource(checkout: checkout, source: source, validate: validate),
                Search: (query, limit) => SearchLibrary(checkout: checkout, limit: limit, query: query),
                Test: request => RunTest(checkout: checkout, request: request, workers: testWorkers)
            ));

            // Standard output is the protocol's alone: a stray write from any code the worker runs (a compile, a launch)
            // lands on standard error instead of corrupting a reply, unless the call opened a capture (RoutedConsole).
            var standardError = Console.Error;

            Console.SetOut(newOut: new RoutedConsole(fallback: standardError));
            Console.SetError(newError: new RoutedConsole(fallback: standardError));

            // Worlds publish their capability files in the user's temporary directory, so following the newest World
            // is following that directory.
            await OperatorMcpServer
                .RunAsync(
                language: language,
                target: (((attachmentPath is null) || string.Equals(a: attachmentPath, b: "latest", comparisonType: StringComparison.OrdinalIgnoreCase))
                    ? Path.GetTempPath()
                    : attachmentPath),
                cancellationToken: stop.Token,
                input: Console.OpenStandardInput(),
                launch: launch,
                output: Console.OpenStandardOutput()
            )
                .ConfigureAwait(continueOnCapturedContext: false);

            return 0;
        } catch (Exception error) when ((error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or System.Net.Sockets.SocketException or System.Text.Json.JsonException or OperationCanceledException or ArgumentException or InvalidOperationException)) {
            Puck.Mcp.AdapterLog.Write(line: $"puck mcp: {error.Message}");

            return 1;
        } finally {
            Console.CancelKeyPress -= cancel;
        }
    }

    public static Command Create() {
        var attachOption = new Option<string?>(name: "--attach") {
            Description = "The attachment file printed by `world.control start` in a running World's console, or `latest` to follow the newest running World across restarts. When omitted with --profile operator, defaults to `latest`. Each tool call attaches on demand, so the adapter may start before any World.",
        };
        var httpOption = new Option<string?>(name: "--http") {
            Description = "The remote MCP deployment configuration — listener, OAuth protected-resource settings, and grants — monitored for grant changes while hosting. Requires --silo.",
        };
        var profileOption = new Option<string?>(name: "--profile") {
            Description = "The local stdio profile. `operator` serves one attachment over this process's standard input and output.",
        };
        var siloOption = new Option<string?>(name: "--silo") {
            Description = "The silo document (puck.silo.configuration.v1) to run, forwarded to Puck.World.Silo unchanged; the MCP extension composes over that host. Requires --http.",
        };
        var installOption = new Option<string?>("--install-root") { Description = "Local launcher install root for the persistent operator session." };
        var buildOption = new Option<string?>("--build-source") { Description = "Completed local CLI build tracked through the development release channel." };
        var checkoutOption = new Option<string?>("--checkout") { Description = "Checkout served by an installed operator adapter." };
        var workerOption = new Option<bool>("--worker") { Description = "Serve one installed backend behind the persistent operator session." };
        var prepareOption = new Option<bool>("--prepare-install") { Description = "Stage and activate a completed local build, then exit." };
        var command = new Command(
            description: "Host the Puck Console over MCP, on local stdio or OAuth-protected HTTP.",
            name: "mcp"
        ) { attachOption, httpOption, profileOption, siloOption, installOption, buildOption, checkoutOption, workerOption, prepareOption };

        command.Detail(detail: """
            Both shapes target MCP 2026-07-28; local stdio also answers the initialize handshake of earlier revisions.

              puck mcp --profile operator [--attach <attachment file|latest>]    local stdio, one attachment
              puck mcp --silo <silo.json> --http <configuration.json>           hosted HTTP over an owned World silo

            The two shapes are exclusive; options never mix across them.
            """);

        profileOption.AcceptOnlyFromAmong(values: ["operator"]);
        command.Validators.Add(item: result => {
            if (((result.GetValue(option: installOption) is null) != (result.GetValue(option: buildOption) is null)) ||
                ((result.GetValue(option: workerOption) || result.GetValue(option: prepareOption)) && (result.GetValue(option: installOption) is null))) {
                result.AddError(errorMessage: "--install-root and --build-source are paired; --worker and --prepare-install require them.");
            }
            var attachmentPath = result.GetValue(option: attachOption);
            var configurationPath = result.GetValue(option: httpOption);
            var profile = result.GetValue(option: profileOption);
            var siloPath = result.GetValue(option: siloOption);
            var stdio = ((attachmentPath is not null) || (profile is not null));
            var hosted = ((configurationPath is not null) || (siloPath is not null));

            if (((result.GetValue(option: installOption) is not null) || (result.GetValue(option: checkoutOption) is not null)) &&
                ((profile != "operator") || hosted)) {
                result.AddError(errorMessage: "Installed adapter options require --profile operator and cannot mix with --silo/--http.");
            }

            if (
                stdio &&
                hosted
            ) {
                result.AddError(errorMessage: "--profile/--attach and --silo/--http are exclusive: local stdio and hosted HTTP are separate processes.");
            } else if (
                stdio &&
                (profile is null)
            ) {
                result.AddError(errorMessage: "Local stdio hosting needs --profile operator.");
            } else if (
                hosted &&
                ((configurationPath is null) || (siloPath is null))
            ) {
                result.AddError(errorMessage: "Hosted HTTP needs both --silo <silo.json> and --http <configuration.json>.");
            } else if (
                !stdio &&
                !hosted
            ) {
                result.AddError(errorMessage: "puck mcp hosts either --profile operator [--attach <attachment file|latest>] or --silo <silo.json> --http <configuration.json>.");
            }
        });
        command.SetAction(action: (parseResult, cancellationToken) => RunAsync(
            attachmentPath: parseResult.GetValue(option: attachOption),
            cancellationToken: cancellationToken,
            configurationPath: parseResult.GetValue(option: httpOption),
            siloPath: parseResult.GetValue(option: siloOption),
            installRoot: parseResult.GetValue(option: installOption),
            buildSource: parseResult.GetValue(option: buildOption),
            checkoutPath: parseResult.GetValue(option: checkoutOption),
            worker: parseResult.GetValue(option: workerOption),
            prepareInstall: parseResult.GetValue(option: prepareOption)
        ));

        return command;
    }
}
