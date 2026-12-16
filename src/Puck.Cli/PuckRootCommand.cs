using System.CommandLine;

using Puck.Cli.Analysis;
using Puck.Cli.Affected;
using Puck.Cli.Architecture;
using Puck.Cli.Automation;
using Puck.Cli.Baselines;
using Puck.Cli.Branding;
using Puck.Cli.Bench;
using Puck.Cli.Canary;
using Puck.Cli.Cartridges;
using Puck.Cli.Channel;
using Puck.Cli.Deps;
using Puck.Cli.Docs;
using Puck.Cli.Firmware;
using Puck.Cli.Format;
using Puck.Cli.Gate;
using Puck.Cli.Host;
using Puck.Cli.Lanes;
using Puck.Cli.Laws;
using Puck.Cli.Locks;
using Puck.Cli.Look;
using Puck.Cli.Map;
using Puck.Cli.Mcp;
using Puck.Cli.Motion;
using Puck.Cli.NuGet;
using Puck.Cli.Official;
using Puck.Cli.Packaging;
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
    // The verbs installed extensions provide, which the root lists whether or not one is installed. Only an invocation of
    // one composes the installation: building the tree for any other verb loads no extension, so an installation no verb
    // reads can never break one.
    private static readonly (string Name, string Extension, string Description)[] ExtensionVerbs = [
        ("azure", "Puck.Cli.Azure", "Build, deploy, publish and verify the Azure production; provided by the Puck.Cli.Azure extension."),
    ];
    // An extension verb: its own command when the invocation names it and its extension is installed, otherwise one that
    // refuses with the reason it is unavailable.
    private static Command ExtensionVerb((string Name, string Extension, string Description) verb, string? invoked, TimeProvider clock) {
        if (!string.Equals(a: invoked, b: verb.Name, comparisonType: StringComparison.Ordinal)) {
            return new UnavailableVerb(description: verb.Description, name: verb.Name, reason: () => (CliExtensions.TryCreateVerb(clock: clock, command: out _, extension: verb.Extension, name: verb.Name, reason: out var why) ? "this command tree was built without composing extensions; invoke the verb through PuckRootCommand.Invoke." : why));
        }
        if (CliExtensions.TryCreateVerb(clock: clock, command: out var command, extension: verb.Extension, name: verb.Name, reason: out var reason)) { return command; }
        return new UnavailableVerb(description: verb.Description, name: verb.Name, reason: () => reason);
    }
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
    /// <summary>The verbs whose measured commands <c>puck measure</c> runs: every timed bench lane, and the sweep.</summary>
    /// <returns>The verbs, made afresh.</returns>
    public static IEnumerable<Command> MeasuredCommands() => [BenchRunner.Create(), SweepCommand.Create()];
    /// <summary>Every checked-in generated file's product: the one registry <c>puck generate</c> holds, which the gate
    /// and CI check.</summary>
    /// <param name="clock">The CLI host's clock.</param>
    /// <returns>The products.</returns>
    public static CliGeneratedProduct[] Products(TimeProvider clock) => [
        ArchitectureCommand.Product,
        .. BaselineProducts.Products(),
        BrandingCommand.Product,
        PackagesCommand.Product,
        SchemaCommand.Product(clock: clock),
        ShaderIncludesCommand.Product,
        WasmStdlibCommand.Product,
        .. WorldsRoot.Products(),
    ];
    // A bootstrap binary cannot start a consumer of the deliberately absent model table.
    public static RootCommand Create(TimeProvider clock, bool schemaBootstrap) => Create(clock: clock, invoked: null, schemaBootstrap: schemaBootstrap);
    /// <summary>Creates the root command for an invocation of <paramref name="invoked"/>.</summary>
    /// <param name="clock">The CLI host's clock.</param>
    /// <param name="invoked">The verb the invocation names (its first argument), or <see langword="null"/>; only an
    /// extension verb named here composes the installed extensions.</param>
    /// <param name="schemaBootstrap">Whether this is the schema bootstrap binary, which carries only <c>generate schema</c>.</param>
    /// <returns>The root command.</returns>
    public static RootCommand Create(TimeProvider clock, string? invoked, bool schemaBootstrap) {
        var shaders = ShadersCommand.Create();
        shaders.Subcommands.Add(ShadeCompileCommand.Create());
        Command[] verbs = (schemaBootstrap ? [GenerateCommand.Create(products: [SchemaCommand.Product(clock: clock)])] : [
            AffectedCommand.Create(),
            AgentsCommand.Create(),
            ArchitectureCommand.Create(),
            ArtifactsCommand.Create(),
            .. ExtensionVerbs.Select(selector: verb => ExtensionVerb(clock: clock, invoked: invoked, verb: verb)),
            AnatomyCommand.Create(),
            BenchRunner.Create(sampleHost: BenchHost()),
            BundleCommand.Create(),
            CanaryCommand.Create(),
            CartridgesCommand.Create(),
            ChannelCommand.Create(),
            DeclarationsCommand.Create(),
            DepsCommand.Create(),
            DocsCommand.Create(),
            FirmwareCommand.Create(),
            FormatCommand.Create(),
            GenerateCommand.Create(products: Products(clock: clock)),
            GateCommand.Create(clock: clock),
            HostCommand.Create(),
            LanesCommand.Create(clock: clock),
            LawsCommand.Create(),
            LeaseCommand.Create(admit: HostAdmission.For(clock: clock), clock: clock, settleWait: (settle, timeout, progress, cancellationToken) => HostQuiet.SettleAsync(cancellationToken: cancellationToken, clock: clock, progress: progress, settle: settle, timeout: timeout)),
            LocksCommand.Create(),
            LookCommand.Create(),
            MeasureCommand.Create(clock: clock, measured: MeasuredCommands, settleWait: (settle, timeout, progress, cancellationToken) => HostQuiet.SettleAsync(cancellationToken: cancellationToken, clock: clock, progress: progress, settle: settle, timeout: timeout)),
            McpCommand.Create(),
            MapCommand.Create(),
            MotionCommand.Create(),
            NuGetCommand.Create(),
            OfficialCommand.Create(),
            PublishCommand.Create(),
            PullRequestCommand.Create(),
            QualifyCommand.Create(),
            ReferencesCommand.Create(),
            ScanCommand.Create(),
            SearchCommand.Create(),
            shaders,
            SweepCommand.Create(),
            SymbolCommand.Create(),
            WasmBuildCommand.Create(),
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

    // An unavailable extension verb refuses before parsing, so any subcommand, option or --help of it is refused with the
    // reason rather than read as unknown.
    private static int? Unavailable(RootCommand root, string[] args) => (((args.Length > 0) && (root.Subcommands.FirstOrDefault(predicate: verb => (verb.Name == args[0])) is UnavailableVerb unavailable))
        ? unavailable.Refuse()
        : null);

    public static int Invoke(string[] args) {
        var root = Create(clock: TimeProvider.System, invoked: args.FirstOrDefault(), schemaBootstrap: SchemaBootstrap.IsBootstrap);

        return (Unavailable(args: args, root: root) ?? CliRoot.Invoke(
            args: args,
            root: root
        ));
    }
    public static async Task<int> InvokeAsync(string[] args) {
        var root = Create(clock: TimeProvider.System, invoked: args.FirstOrDefault(), schemaBootstrap: SchemaBootstrap.IsBootstrap);

        return (Unavailable(args: args, root: root) ?? await CliRoot.InvokeAsync(
            args: args,
            root: root
        ));
    }

    // An extension verb whose extension the invocation could not compose: it keeps its place in the listing and refuses
    // with the reason (a missing or stale installation names the command that installs it).
    private sealed class UnavailableVerb : Command {
        private readonly Func<string> m_reason;

        public UnavailableVerb(string name, string description, Func<string> reason) : base(description: description, name: name) {
            m_reason = reason;
            SetAction(action: _ => Refuse());
        }

        public int Refuse() {
            Console.Error.WriteLine(value: $"puck {Name}: {m_reason()}");

            return CliExit.Refused;
        }
    }
}
