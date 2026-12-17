using System.CommandLine;
using Puck.Cli.Agents;
using Puck.Cli.Analysis;
using Puck.Cli.Architecture;
using Puck.Cli.Docs;
using Puck.Cli.Host;
using Puck.Cli.Locks;
using Puck.Cli.Mcp;
using Puck.Cli.Scan;
using Puck.Cli.Search;
using Puck.Cli.Worktrees;
using Puck.Mcp;

namespace Puck.Cli;

/// <summary>The common root. The full image supplies executable commands where the tools image supplies their contract.</summary>
public static class ToolsRoot {
    public static RootCommand Compose(TimeProvider clock, IEnumerable<Command> engine, Func<string, OperatorLanguage>? language, bool schemaBootstrap = false) {
        var verbs = schemaBootstrap ? engine : [
            AgentsCommand.Create(clock: clock),
            ArchitectureCommand.Create(),
            AnalysisCommand.Create(),
            AnatomyCommand.Create(),
            DeclarationsCommand.Create(),
            DocsCommand.Create(),
            LeaseCommand.Create(clock: clock),
            LocksCommand.Create(),
            McpCommand.Create(language: language),
            MutateCommand.Create(),
            ReferencesCommand.Create(),
            ScanCommand.Create(),
            SearchCommand.Create(),
            SetupCommand.Create(installLauncher: CliLauncher.InstallAsync),
            WorktreesCommand.Create(clock: clock),
            .. engine,
        ];

        return ComposeRoot(verbs: verbs, retired: schemaBootstrap ? null : PuckRetiredVerbs.All);
    }

    private static RootCommand ComposeRoot(IEnumerable<Command> verbs, IReadOnlyList<CliRetiredVerb>? retired) {
        var root = CliRoot.Compose(
            description: "The Puck developer CLI: every repository operation is a verb here.",
            retired: retired,
            verbs: verbs
        );

        _ = root.HintSubcommand(hint: "Use 'puck --help' or 'puck <verb> --help'.", foreignSubcommands: "help");
        _ = root.HintSubcommand(hint: "Did you mean 'puck format'?", foreignSubcommands: "fmt");

        root.Options.OfType<VersionOption>().Single().Action = new RevisionVersionAction();

        return root;
    }

    private sealed class RevisionVersionAction : System.CommandLine.Invocation.AsynchronousCommandLineAction {
        public override async Task<int> InvokeAsync(ParseResult parseResult, CancellationToken cancellationToken = default) {
            var version = (System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(element: typeof(ToolsRoot).Assembly)?.InformationalVersion ?? "0.0.0");
            if (CliRevision.ResolvedKey is { } key) {
                var checkout = SourceTreeStamp.CheckoutAbove(start: Environment.CurrentDirectory);
                var head = "unknown";
                var fallback = "unknown";

                if (checkout is not null) {
                    var engine = (Path.GetFileName(path: CliPaths.Tool) == CliSources.EngineEntry);
                    var revisionTask = CliGit.RunAsync(arguments: ["rev-parse", "--verify", "HEAD"], repository: checkout, cancellationToken: cancellationToken, timeout: TimeSpan.FromSeconds(seconds: 5));
                    var currentTask = CliSources.ReadAsync(checkout: checkout, cancellationToken: cancellationToken, engine: engine);

                    await Task.WhenAll(revisionTask, currentTask);
                    var git = await revisionTask;
                    var current = await currentTask;

                    if (git.ExitCode == 0) { head = git.Stdout.Trim(); }
                    fallback = (current.Key == key) ? "no" : "yes";
                }
                Console.Out.WriteLine(value: $"{version} source={key} checkout={checkout ?? "none"} HEAD={head} fallback={fallback}");
                return CliExit.Success;
            }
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

    public static RootCommand Create() {
        var contract = EngineCommands.Load();

        return Compose(clock: TimeProvider.System, engine: contract.Verbs.Select(selector: static verb => verb.Create()), language: null);
    }

    public static async Task<int> InvokeAsync(string[] args) {
        if (CliBootstrap.SchemaRequested(args: args) && (SourceTreeStamp.CheckoutAbove(start: Environment.CurrentDirectory) is { } checkout)) {
            return await CliBootstrap.RunAsync(args: args, checkout: checkout);
        }
        // A lone version option needs the root's parser and action, but no verb definitions.
        var root = (args is ["--version"]) ? ComposeRoot(verbs: [], retired: null) : Create();

        if (!CliRoot.AcceptsPath(args: args, root: root)) { return CliExit.Refused; }
        var parsed = root.Parse(args: args);

        // The engine validates values with its own parsers. Keep the original arguments intact, including
        // response files and everything after --. Help and incomplete command groups stay local.
        if ((parsed.CommandResult.Command is EngineVerb { Runs: true }) &&
            !root.Options.Any(predicate: option => ((option.Action is not null) && (parsed.Action == option.Action)))) {
            if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repository)) { return CliExit.Refused; }
            return await CliHost.ResolveAsync(args: args, checkout: repository, engine: true);
        }
        return (CliRoot.Validate(result: parsed) is null)
            ? CliExit.Refused
            : await parsed.InvokeAsync(configuration: CliRoot.Invocation());
    }
}
