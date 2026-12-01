using System.CommandLine;

using Puck.Cli.Analysis;
using Puck.Cli.Affected;
using Puck.Cli.Architecture;
using Puck.Cli.Automation;
using Puck.Cli.Baselines;
using Puck.Cli.Branding;
using Puck.Cli.Bench;
using Puck.Cli.Canary;
using Puck.Cli.CartridgeCost;
using Puck.Cli.Cartridges;
using Puck.Cli.Channel;
using Puck.Cli.Counters;
using Puck.Cli.Deps;
using Puck.Cli.Determinism;
using Puck.Cli.Docs;
using Puck.Cli.Evals;
using Puck.Cli.Firmware;
using Puck.Cli.FontAtlas;
using Puck.Cli.Format;
using Puck.Cli.Gate;
using Puck.Cli.Host;
using Puck.Cli.Landing;
using Puck.Cli.Lanes;
using Puck.Cli.Laws;
using Puck.Cli.Locks;
using Puck.Cli.Mcp;
using Puck.Cli.Motion;
using Puck.Cli.NuGet;
using Puck.Cli.Official;
using Puck.Cli.Packaging;
using Puck.Cli.Parity;
using Puck.Cli.PublishRelease;
using Puck.Cli.PullRequest;
using Puck.Cli.Qualification;
using Puck.Cli.Scan;
using Puck.Cli.Schema;
using Puck.Cli.Search;
using Puck.Cli.Shaders;
using Puck.Cli.Sweep;
using Puck.Cli.WasmStdlib;
using Puck.Cli.WorktreeReport;

namespace Puck.Cli;

/// <summary>
/// The <c>puck</c> command tree: one root composes every verb assembly's verbs, and the process entry point and
/// in-process self-invocations both go through <see cref="InvokeAsync(string[])"/>.
/// </summary>
public static class PuckRootCommand {
    /// <summary>Creates the root command. <paramref name="clock"/> is the CLI host's one clock: every deadline a verb
    /// puts on a process, a connection, a lease, or a request runs on it.</summary>
    /// <param name="clock">The CLI host's clock; <see cref="TimeProvider.System"/> for a real invocation.</param>
    /// <returns>The root command: its verbs in ordinal name order, its help naming the tool <see cref="CliHelp.ToolName"/>,
    /// and every action guarded by <see cref="CliExit.Guard"/>.</returns>
    public static RootCommand Create(TimeProvider clock) => Create(clock: clock, schemaBootstrap: SchemaBootstrap.IsBootstrap);
    // The bench lanes read the host through the probe `puck host load`, the gate and the leases use, made on first use so
    // a verb that measures nothing never pays its process walk.
    private static BenchHostSample BenchHost() {
        Puck.Cli.Host.HostProbe? probe = null;
        var gate = new Lock();

        return () => {
            lock (gate) {
                probe ??= new Puck.Cli.Host.HostProbe(checkoutRoot: Environment.CurrentDirectory);
                var sample = probe.Sample(firstInterval: TimeSpan.FromMilliseconds(milliseconds: 250));

                return new BenchHostReading(CpuPercent: sample.CpuPercent, FreeRamGb: sample.FreeRamGb, GpuHolder: sample.GpuHolder, HeavyTestHolder: sample.HeavyTestHolder);
            }
        };
    }
    // A bootstrap binary cannot start a consumer of the deliberately absent model table.
    public static RootCommand Create(TimeProvider clock, bool schemaBootstrap) {
        var shaders = ShadersCommand.Create();
        shaders.Subcommands.Add(ShadeCompileCommand.Create());
        shaders.Subcommands.Add(ShadeCompileCommand.CreateFunctionMemory());
        var declarations = DeclarationsCommand.Create();
        declarations.Subcommands.Add(PuckSymbolsCommand.Create(declarationsOnly: true));
        var references = ReferencesCommand.Create();
        references.Subcommands.Add(PuckSymbolsCommand.Create(declarationsOnly: false));
        Command[] verbs = (schemaBootstrap ? [SchemaCommand.Create(clock: clock)] : [
            AffectedCommand.Create(),
            AgentsCommand.Create(),
            ArchitectureCommand.Create(),
            ArtifactsCommand.Create(),
            .. CliExtensions.Installed.Contributions<WorldReleaseHost>().Select(entry => entry.Value.CreateCommand(clock: clock)),
            BaselinesCommand.Create(),
            BenchRunner.Create(clock: clock, sampleHost: BenchHost()),
            BenchmarkCommand.Create(sampleHost: BenchHost()),
            BrandingCommand.Create(),
            BundleCommand.Create(),
            CanaryCommand.Create(),
            CartridgeCostCommand.Create(),
            CartridgesCommand.Create(),
            ChannelCommand.Create(),
            CountersCommand.Create(),
            declarations,
            DepsCommand.Create(),
            DeterminismCommand.Create(),
            DocsCommand.Create(),
            EvalsCommand.Create(clock: clock),
            FirmwareCommand.Create(),
            FontAtlasCommand.Create(),
            FormatCommand.Create(),
            GateCommand.Create(clock: clock),
            HostCommand.Create(),
            LandingCommand.Create(),
            LanesCommand.Create(clock: clock),
            LawsCommand.Create(),
            LeaseCommand.Create(admit: HostAdmission.For(clock: clock), clock: clock, settleWait: (settle, timeout, progress, cancellationToken) => HostQuiet.SettleAsync(cancellationToken: cancellationToken, clock: clock, progress: progress, settle: settle, timeout: timeout)),
            LocksCommand.Create(),
            MeasureCommand.Create(clock: clock, settleWait: (settle, timeout, progress, cancellationToken) => HostQuiet.SettleAsync(cancellationToken: cancellationToken, clock: clock, progress: progress, settle: settle, timeout: timeout)),
            McpCommand.Create(),
            MotionCommand.Create(),
            NuGetCommand.Create(),
            OfficialCommand.Create(),
            PackagesCommand.Create(),
            ParityCommand.Create(),
            PublishCommand.Create(),
            PullRequestCommand.Create(),
            QualifyCommand.Create(),
            references,
            ScanCommand.Create(),
            SchemaCommand.Create(clock: clock),
            SearchCommand.Create(),
            shaders,
            SweepCommand.Create(),
            WasmBuildCommand.Create(),
            WasmStdlibCommand.Create(),
            WorktreeReportCommand.Create(clock: clock),
            WorldCommand.Create(clock: clock),
            .. WorldsRoot.Verbs(),
        ]);

        var root = CliRoot.Compose(
            description: "The Puck developer CLI: every repository operation is a verb here.",
            verbs: verbs
        );

        root.Options.OfType<VersionOption>().Single().Action = new RevisionVersionAction();

        return root;
    }

    // puck --version: the package version with the commit the build was made at as build metadata, then, on standard
    // error, whether the checkout it runs in has moved past that commit (CliRevision.Built).
    private sealed class RevisionVersionAction : System.CommandLine.Invocation.AsynchronousCommandLineAction {
        public override async Task<int> InvokeAsync(ParseResult parseResult, CancellationToken cancellationToken = default) {
            var version = (System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(element: typeof(PuckRootCommand).Assembly)?.InformationalVersion ?? "0.0.0");
            var revision = CliRevision.Built;

            Console.Out.WriteLine(value: CliRevision.Describe(
                revision: revision,
                version: version
            ));

            if (await CliRevision.StaleWarningAsync(
                built: revision,
                cancellationToken: cancellationToken
            ).ConfigureAwait(continueOnCapturedContext: false) is { } warning) {
                Console.Error.WriteLine(value: warning);
            }

            return 0;
        }
    }

    public static int Invoke(string[] args) => CliRoot.Invoke(
        args: args,
        root: Create(clock: TimeProvider.System)
    );
    public static Task<int> InvokeAsync(string[] args) => CliRoot.InvokeAsync(
        args: args,
        root: Create(clock: TimeProvider.System)
    );
}
