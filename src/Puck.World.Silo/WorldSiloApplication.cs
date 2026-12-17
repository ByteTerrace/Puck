using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Puck.Abstractions;
using Puck.Abstractions.Machines;
using Puck.Commands;
using Puck.Hosting;
using Puck.Launcher;
using Puck.Platform.Linux;
using Puck.World.Machines;
using Puck.World.Server;

namespace Puck.World.Silo;

/// <summary>Composes and runs the silo over its built-in and installed extensions.</summary>
public static class WorldSiloApplication {
    /// <summary>Composes the silo's extensions: its built-in <see cref="WorldServerExtension"/> and every extension
    /// installed in the given directories.</summary>
    /// <param name="directories">The extensions directories to search.</param>
    /// <returns>The silo's composed set.</returns>
    /// <exception cref="PuckExtensionException">An installation or composition conflict.</exception>
    public static PuckExtensionSet ComposeExtensions(IEnumerable<string> directories) => PuckExtensionDiscovery.Compose(
        builtIns: [new WorldServerExtension()],
        directories: directories
    );
    /// <summary>Attaches the silo console to its pending-verb table the way the World host does: a late verdict and
    /// an evicted line print, and an eviction counts in <c>wire.errors</c>. The silo hands the result to
    /// <see cref="WorldSiloHost.AnswerDeferredVerbs"/>, whose rows' echoes count a late refusal there too.</summary>
    /// <param name="services">The built silo's services, holding its <see cref="Puck.World.Protocol.WorldDeferredVerbEchoes"/>
    /// and <see cref="CommandRegistry"/>.</param>
    /// <returns>The attached answers.</returns>
    public static WorldDeferredVerbAnswers AnswerDeferredVerbs(IServiceProvider services) => WorldDeferredVerbAnswers.Attach(
        echoes: services.GetRequiredService<Puck.World.Protocol.WorldDeferredVerbEchoes>(),
        registry: services.GetRequiredService<CommandRegistry>()
    );
    /// <summary>Returns the source the silo's console registry reads authored commands through: a line's slot names
    /// the row whose session submitted it (<see cref="SiloConsoleRouting.TryResolveWorldId"/>), and the row's live
    /// document's <c>commands</c> answer it, so each row hears its own world's commands and the administrative
    /// session (slot 0) hears none.</summary>
    /// <param name="routing">The silo's slot-to-row table.</param>
    /// <param name="definitionOf">Returns an admitted row's live document, or <see langword="null"/> once the row is
    /// gone.</param>
    /// <returns>The slot-keyed source <see cref="CommandRegistry.UseAuthoredCommands"/> takes.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static Func<int, AuthoredCommandSet> RowCommands(SiloConsoleRouting routing, Func<string, WorldDefinition?> definitionOf) {
        ArgumentNullException.ThrowIfNull(argument: routing);
        ArgumentNullException.ThrowIfNull(argument: definitionOf);

        return slot => ((routing.TryResolveWorldId(slot: slot, worldId: out var worldId) && (definitionOf(arg: worldId) is { } definition))
            ? WorldConsoleCommands.For(definition: definition)
            : AuthoredCommandSet.Empty);
    }
    /// <summary>Runs the ordinary silo with the extensions installed in the directories --extensions-dir names, or in the
    /// ones every host searches when it is absent (<see cref="WorldFolderTrust.ExtensionDirectories"/>).</summary>
    /// <param name="args">The silo's ordinary command-line arguments.</param>
    /// <param name="cancellationToken">Stops the host through its normal lifecycle.</param>
    /// <returns>The process exit code.</returns>
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default) {
        var siloOption = new Option<string?>(name: "--silo") {
            DefaultValueFactory = static _ => null,
            Description = "The silo document (puck.silo.configuration.v1) to load. Required.",
        };
        var extensionsDirOption = new Option<string[]>(name: "--extensions-dir") {
            Arity = ArgumentArity.OneOrMore,
            DefaultValueFactory = static _ => [],
            Description = "A directory of native extensions to load, each as <name>/<name>.dll, in place of the ones beside this program and in the checkout it was built in. Repeat it for several. The current directory is never searched.",
        };
        var mcpOption = new Option<string?>(name: "--mcp") {
            DefaultValueFactory = static _ => null,
            Description = "Optional path to the control configuration (remote.json) the installed hosted control reads. Refused when no installed extension contributes one.",
        };
        // A host choice, never world-authored: how many threads may run a master step's rows and their partitions.
        var workersOption = new Option<int?>(name: "--workers") {
            CustomParser = static result => {
                if ((result.Tokens.Count == 1) && int.TryParse(s: result.Tokens[0].Value, provider: System.Globalization.CultureInfo.InvariantCulture, result: out var workers) && (workers >= 0)) {
                    return workers;
                }
                result.AddError(errorMessage: "--workers must be 0 (the machine's logical processor count) or a positive thread count.");
                return null;
            },
            DefaultValueFactory = static _ => null,
            Description = "The threads that run a master step's rows, the step thread included: 1 steps every row on the step thread, and 0 (the default) uses the machine's logical processor count. State is identical at every count.",
        };
        var launchCommand = new RootCommand(description: "Puck World Silo") {
            extensionsDirOption,
            mcpOption,
            siloOption,
            workersOption,
        };
        var parseResult = launchCommand.Parse(args);

        if (parseResult.GetValue(option: siloOption) is not { Length: > 0 } siloPath) {
            Console.Error.WriteLine(value: "--silo <path> is required.");

            return 1;
        }
        var extensionsDirectories = (parseResult.GetValue(option: extensionsDirOption) ?? []);

        if (extensionsDirectories.FirstOrDefault(predicate: static directory => !Directory.Exists(path: directory)) is { } absent) {
            Console.Error.WriteLine(value: $"--extensions-dir '{absent}' does not exist.");

            return 1;
        }

        PuckExtensionSet extensions;
        WorldMachineCatalog machineCatalog;

        try {
            extensions = ComposeExtensions(directories: WorldFolderTrust.Process.ExtensionDirectories(named: extensionsDirectories));
            machineCatalog = WorldMachineCatalog.From(extensions: extensions);
        } catch (Exception error) when ((error is PuckExtensionException or ArgumentException)) {
            Console.Error.WriteLine(value: $"[silo] extensions refused: {error.Message}");

            return 1;
        }
        if (!WorldSiloDefinitionSerialization.TryLoadFile(
            clusteringKinds: WorldSiloExtensions.ClusteringKinds,
            definition: out var definition,
            path: siloPath,
            reason: out var loadReason
        )) {
            Console.Error.WriteLine(value: $"--silo could not be read: {loadReason}");

            return 1;
        }
        var builder = Host.CreateApplicationBuilder(settings: new HostApplicationBuilderSettings {
            Args = args,
            ContentRootPath = WorldFolderTrust.Process.HostContentRoot,
        });
        // Standard output carries the tagged console answers a driving script reads; every log line goes to standard
        // error beside the narration.
        builder.Logging.AddConsole(configure: static options => options.LogToStandardErrorThreshold = LogLevel.Trace);
        // Orleans' own INFO-level startup narration (cluster config dumps, membership chatter) would otherwise bury the
        // engine's own [world.listen: bound …]/[silo.*] lines a driving script polls for.
        builder.Logging.AddFilter(
            category: "Orleans",
            level: LogLevel.Warning
        );
        builder.Logging.AddFilter(
            category: "Microsoft.Orleans",
            level: LogLevel.Warning
        );
        builder.Services.AddSingleton(implementationInstance: definition!);
        builder.Services.AddSingleton(implementationInstance: machineCatalog);
        // The one worker-count setting, and the pool sized from it that a master step's wave of rows forks onto (the
        // container disposes it, joining its threads).
        builder.Services.AddSingleton(implementationInstance: new Puck.Hosting.Jobs.JobWorkers(requested: (parseResult.GetValue(option: workersOption) ?? 0)));
        builder.Services.AddSingleton<Puck.Hosting.Jobs.JobPool>();
        Puck.Storage.DependencyInjection.PuckStorageServiceRegistration.AddCore(services: builder.Services);
        try {
            WorldSiloExtensions.Add(
                definition: definition!,
                extensions: extensions,
                services: builder.Services
            );
            builder.Services.AddPuckExtensions(
                controlConfiguration: ((parseResult.GetValue(option: mcpOption) is { Length: > 0 } mcpConfigPath)
                    ? mcpConfigPath
                    : null),
                extensions: extensions
            );
        } catch (Exception error) when ((error is PuckExtensionException or ArgumentException)) {
            Console.Error.WriteLine(value: $"[silo] extensions refused: {error.Message}");

            return 1;
        }
        SiloTelemetry? telemetry = null;

        // The sink is created here, before the host, so the narration writers below can reach it; the logging framework
        // owns and disposes it as one of its providers.
        if (definition!.Lifecycle?.Telemetry is { } telemetrySelection) {
            try {
                telemetry = new SiloTelemetry(
                    clock: TimeProvider.System,
                    sink: extensions.Select<WorldSiloTelemetryProvider>(key: telemetrySelection.Type, purpose: "Silo telemetry").Create(telemetrySelection.Settings)
                );
            } catch (Exception error) when ((error is PuckExtensionException or ArgumentException or IOException or UnauthorizedAccessException)) {
                Console.Error.WriteLine(value: $"[silo] telemetry refused: {error.Message}");

                return 1;
            }
            builder.Logging.AddProvider(provider: telemetry);
        }
        builder.Services.AddSingleton<SiloConsoleTagging>();
        // Registered ahead of AddLauncherHeadlessTerminal's own TryAddSingleton<TextCommandSource> below, so this — every
        // line tagged '[silo] ' — is the one that wins; the desktop's own registration (untagged, tape-recording) is
        // exactly what AddLauncherHeadlessTerminal would otherwise add.
        builder.Services.AddSingleton(implementationFactory: static sp => new TextCommandSource(
            onResult: (_, result) => sp.GetRequiredService<SiloConsoleTagging>().WriteTagged(
                result: result,
                tag: "silo"
            ),
            registry: sp.GetRequiredService<CommandRegistry>()
        ));
        builder.Services.AddSingleton(implementationFactory: static sp => new SiloConsoleRouting(
            source: () => sp.GetRequiredService<TextCommandSource>(),
            tagging: sp.GetRequiredService<SiloConsoleTagging>()
        ));
        builder.Services.AddSingleton<IWorldConsoleAuthority, SiloConsoleAuthority>();
        builder.Services.AddSingleton<ICommandAuthority>(sp => sp.GetRequiredService<IWorldConsoleAuthority>());
        builder.Services.AddSingleton<IControlSessionHost, SiloControlSessionHost>();
        builder.Services.AddSingleton(implementationFactory: static sp => new WorldSiloHost(
            blobStore: sp.GetRequiredService<Puck.Storage.IObjectBlobStore>(),
            definition: sp.GetRequiredService<WorldSiloDefinition>(),
            routing: sp.GetRequiredService<SiloConsoleRouting>(),
            storageTarget: sp.GetRequiredService<Puck.Storage.ObjectStorageTarget>(),
            machineCatalog: sp.GetRequiredService<WorldMachineCatalog>(),
            contentAdmissionPolicy: sp.GetService<IMachineContentAdmissionPolicy>(),
            extensions: sp.GetRequiredService<PuckExtensionSet>(),
            jobs: sp.GetRequiredService<Puck.Hosting.Jobs.JobPool>()
        ));
        builder.Services.AddSingleton<IWorldWaitGateResolver>(implementationFactory: static sp => sp.GetRequiredService<WorldSiloHost>());
        builder.Services.AddHostedService<WorldSiloActivations>();
        builder.Services.AddSingleton<ICommandModule, SiloCommandModule>();
        builder.Services.AddSingleton<ICommandModule, WorldWaitCommandModule>();
        builder.Services.AddSingleton<ICommandModule, WorldNetworkCommandModule>();
        builder.Services.AddSingleton<Puck.World.Protocol.WorldDeferredVerbEchoes>();
        builder.Services.AddSingleton<ICommandModule, WorldStateCommandModule>();
        builder.Services.AddSingleton<ICommandModule, WorldExtensionsCommandModule>();
        builder.Services.AddSingleton<ICommandModule, WorldMachineCommandModule>();
        // A bare router/registry: the silo embodies no local seats and drives no physical input, so the bindings and
        // principal resolver below bind nothing and claim no principal — HeadlessTickHostedService still requires exactly
        // one IFixedStepSimulation paired with exactly one InputRouter, so this is the minimal pair that satisfies it
        // without AddFixedStepSimulation's seat-oriented registration.
        builder.Services.AddSingleton<WorldSiloSimulation>();
        builder.Services.AddSingleton<IFixedStepSimulation>(implementationFactory: static sp => sp.GetRequiredService<WorldSiloSimulation>());
        builder.Services.AddSingleton<IInputBindings, WorldSiloBareInputBindings>();
        builder.Services.AddSingleton<IPrincipalResolver, WorldSiloBarePrincipalResolver>();
        builder.Services.AddSingleton(implementationFactory: static sp => new InputRouter(
            bindings: sp.GetRequiredService<IInputBindings>(),
            clock: sp.GetRequiredService<IInputClock>(),
            principalResolver: sp.GetRequiredService<IPrincipalResolver>(),
            registry: sp.GetRequiredService<CommandRegistry>()
        ));
        builder.Services.AddLauncherHeadlessTerminal(readStandardInput: false);
        // The container's tick pacer sleeps on the platform's precision wait. A silo started on Windows registers
        // none, so its pacer sleeps in coarse steps.
        if (OperatingSystem.IsLinux()) {
            builder.Services.AddLinuxPrecisionWaiter();
        }
        builder.Services.AddHostedService(implementationFactory: static sp => new SiloStdinRouter(
            administrative: sp.GetRequiredService<TextCommandSource>(),
            host: sp.GetRequiredService<WorldSiloHost>(),
            routing: sp.GetRequiredService<SiloConsoleRouting>()
        ));
        builder.UseOrleans(configureDelegate: siloBuilder => WorldSiloExtensions.ConfigureClustering(
            builder: siloBuilder,
            definition: definition!
        ));
        if (definition!.Lifecycle is { } lifecycle) {
            builder.Services.Configure<HostOptions>(configureOptions: options => options.ShutdownTimeout = TimeSpan.FromSeconds(seconds: (lifecycle.ShutdownSeconds + 5)));
            builder.Services.AddHostedService<WorldSiloLifecycleService>();
        }
        // Every stdout/stderr line a silo run writes from here on carries a '[<row>] '/'[silo] ' prefix (SiloConsoleTagging
        // handles verb output directly; this writer catches engine narration written straight to Console.Out/Error).
        Console.SetOut(newOut: new SiloNarrationWriter(forward: telemetry is null ? null : telemetry.Narrate, inner: Console.Out));
        Console.SetError(newError: new SiloNarrationWriter(forward: telemetry is null ? null : telemetry.Narrate, inner: Console.Error));
        var host = builder.Build();
        // The silo's own boot-free WorldInstanceHost carries every row this silo ever admits, so one attach here reaches
        // its cross-row/host-level narration for the run's whole lifetime — each admitted row's own WorldServer.Output
        // still narrates unbound (a row activates well after this point; see WorldGrain).
        host.Services.GetRequiredService<WorldSiloHost>().Instances.AttachNarrationSink(sink: new WorldConsoleNarrationSink());
        BackgroundService[] backgroundServices;

        // Resolving the hosted services runs each contributed factory, which is where a hosted control reads its
        // configuration and selects among the installed providers.
        try { backgroundServices = [.. host.Services.GetServices<IHostedService>().OfType<BackgroundService>()]; } catch (Exception error) when ((error is PuckExtensionException or ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)) {
            // The narration writer installed above tags this line.
            Console.Error.WriteLine(value: $"extensions refused: {error.Message}");
            if (host is IAsyncDisposable disposable) { await disposable.DisposeAsync(); } else { host.Dispose(); }

            return 1;
        }
        var silo = host.Services.GetRequiredService<WorldSiloHost>();

        silo.AnswerDeferredVerbs(answers: AnswerDeferredVerbs(services: host.Services));
        var registry = host.Services.GetRequiredService<CommandRegistry>();

        registry.UseAuthoredCommands(source: RowCommands(
            definitionOf: worldId => (silo.Instances.TryGet(instance: out var instance, name: worldId) ? instance!.Server.Definition : null),
            routing: host.Services.GetRequiredService<SiloConsoleRouting>()
        ));
        registry.UseVerbCatalog(catalog: WorldConsoleVerbCatalog.Lookup);
        HostResourceUnavailableException? unavailable = null;

        try {
            await host.RunAsync(token: cancellationToken);
        } catch (Orleans.Runtime.OrleansLifecycleCanceledException) {
            // A quit that lands before Orleans' own startup lifecycle finishes cancels that lifecycle — an ordinary
            // shutdown race, not a fault; every terminal command already ran on the tick thread before this unwound.
        } catch (Exception failure) when ((LauncherHostRun.FindUnavailable(exception: failure) is { } found)) {
            unavailable = found;
        } catch (Exception failure) when (backgroundServices.Any(predicate: static service => (service.ExecuteTask?.IsFaulted == true))) {
            // A StopHost host rethrows the background failure that stopped it once shutdown (and the drain) has run.
            // The host logged that failure with its trace; the run reports it as a failed worker below.
            Console.Error.WriteLine(value: $"[silo.host: stopped by a failed service ({failure.Message.ReplaceLineEndings(replacementText: " ")})]");
        }
        var faulted = backgroundServices.Where(predicate: static service => (service.ExecuteTask?.IsFaulted == true)).ToArray();

        // A listener this host cannot bind ends a failed run as an unsupported environment, the shape World's own host
        // reports. A row door's failure reaches the faulted activation across a grain call, which need not preserve its
        // type, so the silo's own copy is read before the faults themselves. A run that ended normally reports nothing.
        if (faulted.Length > 0) {
            unavailable ??= (silo.HostUnavailable ?? faulted
                .Select(selector: static service => LauncherHostRun.FindUnavailable(exception: service.ExecuteTask!.Exception!))
                .FirstOrDefault(predicate: static found => (found is not null)));
        }
        if (unavailable is not null) {
            return LauncherHostRun.ReportUnsupported(
                error: Console.Error,
                label: "silo",
                unavailable: unavailable
            );
        }
        // StopHost supervises background failures but does not set the process exit code. A failed configured
        // service must remain a failed worker to Docker/systemd even when shutdown itself drains successfully.
        return ((faulted.Length > 0)
            ? 1
            : Environment.ExitCode
        );
    }
}
