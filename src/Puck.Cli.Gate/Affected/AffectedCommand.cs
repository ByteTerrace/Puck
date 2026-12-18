using System.CommandLine;
using Puck.Cli.Architecture;
using Puck.Cli.Canary;

namespace Puck.Cli.Affected;

/// <summary>
/// <c>puck affected</c> — names what a change reaches, and runs nothing: the project graph chooses the suites, a changed
/// test source or disclosure fixture chooses its <c>puck test</c> path, and the manifests, the documents they reach and
/// the World's own sources choose the canaries. <c>puck gate</c> runs the plan.
/// </summary>
public static class AffectedCommand {
    /// <summary>The tree of the repository's world asset packages, repository-relative.</summary>
    public const string ShippedTree = "worlds";

    /// <summary>The trees a canary's world documents, the sources they lower from, and every file their compiles read
    /// are authored in: what a revision's document composer needs exported.</summary>
    public static IReadOnlyList<string> DocumentTrees { get; } = [
        "tests/Puck.World.Canaries",
        "tests/Puck.World.Verdicts",
        "tests/Puck.Counters",
        "worlds",
    ];

    private const string Verb = "affected";

    /// <summary>The suffix of a disclosure fixture beside its <c>.puck</c> world, as the World's own reader spells it
    /// (<c>WorldDisclosureFixture.Suffix</c>, held equal by a law): the planner reads no World runtime.</summary>
    public const string DisclosureFixtureSuffix = ".disclosure.json";

    /// <summary>Reads the working tree's changes against <paramref name="since"/>: tracked files that differ from it,
    /// staged or not, plus untracked files git does not ignore; and of those, the ones deleted since it.</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <param name="since">The base revision.</param>
    /// <param name="changed">Every changed path, repository-relative, in ordinal order.</param>
    /// <param name="deleted">The changed paths deleted since the base.</param>
    /// <param name="error">Why git could not answer, or empty.</param>
    /// <returns><see langword="true"/> when the changes were read.</returns>
    public static bool TryReadChanged(string repositoryRoot, string since, out IReadOnlyList<string> changed, out IReadOnlySet<string> deleted, out string error) {
        changed = [];
        deleted = new HashSet<string>(comparer: StringComparer.Ordinal);

        var diff = CliGit.Run(repositoryRoot, "diff", "--name-only", "--no-renames", since);

        if (diff.ExitCode != 0) {
            error = $"git diff against '{since}' failed: {diff.Stderr.Trim()}";

            return false;
        }

        var removed = CliGit.Run(repositoryRoot, "diff", "--name-only", "--no-renames", "--diff-filter=D", since);

        if (removed.ExitCode != 0) {
            error = $"git diff against '{since}' failed: {removed.Stderr.Trim()}";

            return false;
        }

        var untracked = CliGit.Run(repositoryRoot, "ls-files", "--others", "--exclude-standard");

        if (untracked.ExitCode != 0) {
            error = $"git ls-files failed: {untracked.Stderr.Trim()}";

            return false;
        }

        changed = [.. CliText.Lines(text: diff.Stdout).Concat(second: CliText.Lines(text: untracked.Stdout)).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)];
        deleted = CliText.Lines(text: removed.Stdout).ToHashSet(comparer: StringComparer.Ordinal);
        error = string.Empty;

        return true;
    }

    // The projects the seeds are built from, the seeds included.
    private static HashSet<string> Closure(ArchitectureModel model, IEnumerable<string> seeds) {
        return ArchitectureGraph.Reach(seeds: seeds, references: name => (model.Projects.TryGetValue(key: name, value: out var project) ? project.References : []));
    }

    /// <summary>Reads every canary as selection sees it: its directory, and the worlds, scripts and fixtures its legs
    /// name. Every manifest is loaded strictly, so one that does not load refuses the plan by name.</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <param name="canaries">The canaries, on success.</param>
    /// <param name="error">Why the manifests could not be read, or empty.</param>
    /// <returns>Whether the manifests were read.</returns>
    public static bool TryCanaries(string repositoryRoot, out AffectedCanary[] canaries, out string error) {
        canaries = [];

        if (!CanaryManifestLoader.TryLoadAll(error: out error, manifests: out var manifests, repositoryRoot: repositoryRoot)) {
            return false;
        }

        canaries = [.. manifests.Select(selector: manifest => new AffectedCanary(
            Directory: Puck.Abstractions.PuckPaths.Relative(path: manifest.DirectoryPath, relativeTo: repositoryRoot),
            Files: [.. new[] { manifest.Positive, manifest.Discriminating }
                .SelectMany(selector: static leg => new[] { leg.WorldPath, leg.ScriptPath, leg.Relaunch?.ScriptPath, leg.Relaunch?.WorldSourcePath })
                .Concat(second: manifest.Fixtures)
                .OfType<string>()
                .Select(selector: path => Puck.Abstractions.PuckPaths.Relative(path: path, relativeTo: repositoryRoot))],
            Id: manifest.Id
        ))];

        return true;
    }
    /// <summary>Returns the <c>puck test</c> paths a changed, present file selects: a <c>.puck</c> source that declares
    /// <c>test</c> blocks, a disclosure fixture, and the fixture beside a changed <c>.puck</c> world.</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <param name="path">The changed file, repository-relative with forward slashes.</param>
    /// <returns>The test paths, repository-relative.</returns>
    public static IReadOnlyList<string> TestPaths(string repositoryRoot, string path) {
        if (path.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: DisclosureFixtureSuffix)) {
            return [path];
        }
        if (!path.EndsWith(comparisonType: StringComparison.Ordinal, value: ".puck")) {
            return [];
        }

        var fixture = (path[..^".puck".Length] + DisclosureFixtureSuffix);

        return [
            .. (File.ReadLines(path: Path.Combine(path1: repositoryRoot, path2: path)).Any(predicate: static line => line.TrimStart().StartsWith(comparisonType: StringComparison.Ordinal, value: "test \"")) ? [path] : Array.Empty<string>()),
            .. (File.Exists(path: Path.Combine(path1: repositoryRoot, path2: fixture)) ? [fixture] : Array.Empty<string>()),
        ];
    }

    // The kinds of file a canary's documents can reach: worlds, graph documents and other JSON fixtures, .puck
    // sources, and shader sources.
    private static readonly string[] ReachableExtensions = [".json", ".puck", ".hlsl", ".hlsli"];

    /// <summary>Returns every project in the repository's graph as selection sees it.</summary>
    /// <param name="model">The repository's project graph.</param>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <returns>The projects.</returns>
    public static AffectedProject[] Projects(ArchitectureModel model, string repositoryRoot) => [.. model.Projects.Values.Select(selector: project => {
        var directory = Puck.Abstractions.PuckPaths.Relative(
            path: Path.GetDirectoryName(path: project.File)!,
            relativeTo: repositoryRoot
        );

        return new AffectedProject(
            Directory: directory,
            IsSuite: directory.StartsWith(comparisonType: StringComparison.Ordinal, value: "tests/"),
            Name: project.Name,
            References: project.References
        );
    })];
    /// <summary>Plans what the working tree's changes against <paramref name="since"/> need, reading the changes once.</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <param name="since">The base revision.</param>
    /// <param name="changed">The changed files the plan was made from.</param>
    /// <param name="plan">The plan.</param>
    /// <param name="error">The refusal, or empty.</param>
    /// <returns><see langword="true"/> when the plan was made.</returns>
    public static bool TryPlan(string repositoryRoot, string since, out IReadOnlyList<string> changed, out AffectedPlan? plan, out string error) {
        plan = null;

        if (!TryReadChanged(changed: out changed, deleted: out var deleted, error: out error, repositoryRoot: repositoryRoot, since: since)) {
            return false;
        }

        var model = ArchitectureModel.Load(repositoryRoot: repositoryRoot);
        var projects = Projects(model: model, repositoryRoot: repositoryRoot);

        if (!TryCanaries(canaries: out var canaries, error: out error, repositoryRoot: repositoryRoot)) {
            return false;
        }

        var closure = Closure(model: model, seeds: ["Puck.World"]);

        // Reading every canary world is the cost of this map, so it is built only for a change a document can reach; the
        // base's map, over the tree the base recorded, only for a deleted file one can reach.
        var workingTree = new AffectedWorkingTree(root: repositoryRoot);
        using var baseTree = new AffectedRevisionTree(documentTrees: AffectedCommand.DocumentTrees, revision: since, root: repositoryRoot);
        // Each tree's kernels and post-process packages are read once, for its documents' reach.
        var workingShaders = new AffectedShaders(projects: projects, tree: workingTree);
        var baseShaders = new AffectedShaders(projects: projects, tree: baseTree);
        var reachedBy = new Lazy<IReadOnlyDictionary<string, IReadOnlySet<string>>>(valueFactory: () => AffectedDocuments.ReachedBy(
            canaries: canaries,
            packageFiles: workingShaders.FilesOf,
            tree: workingTree
        ));
        var recordedReachedBy = new Lazy<IReadOnlyDictionary<string, IReadOnlySet<string>>>(valueFactory: () => AffectedDocuments.ReachedBy(
            canaries: canaries,
            packageFiles: baseShaders.FilesOf,
            tree: baseTree
        ));
        IReadOnlySet<string> none = new HashSet<string>();

        bool Reachable(string path) => ReachableExtensions.Any(predicate: extension => path.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: extension));

        // The paths the World build reads, the same roots its build key hashes: a build-infrastructure change outside
        // them leaves every World a canary boots unchanged. Walked only when such a change is present.
        var worldRoots = new Lazy<IReadOnlyList<string>>(valueFactory: () => ProjectClosure.Walk(repositoryRoot: repositoryRoot).Roots);

        bool WorldInput(string path) => worldRoots.Value.Any(predicate: root => (string.Equals(a: path, b: root, comparisonType: StringComparison.Ordinal) || path.StartsWith(comparisonType: StringComparison.Ordinal, value: (root + "/"))));

        // Reading the base revision's documents exports its files (RevisionExport), which a stalled or failing
        // git refuses by name.
        try {
            plan = AffectedSelection.Select(
                canaries: canaries,
                changed: changed,
                consumersOf: AffectedConsumers.Search(projects: projects, repositoryRoot: repositoryRoot),
                linkedBy: AffectedConsumers.Linking(projects: projects, repositoryRoot: repositoryRoot),
                testPaths: path => TestPaths(path: path, repositoryRoot: repositoryRoot),
                projects: projects,
                canariesReaching: path => ((Reachable(path: path) && reachedBy.Value.TryGetValue(key: path, value: out var reaching))
                    ? reaching
                    : none),
                worldClosure: closure,
                worldInput: WorldInput,
                compiledUnchanged: AffectedCompiledWorlds.Unchanged(changed: changed, repositoryRoot: repositoryRoot, since: since).Contains,
                triviaOnly: path => AffectedCSharpTrivia.IsUnchanged(after: workingTree, before: baseTree, path: path),
                proseOnly: path => AffectedManifestProse.IsUnchanged(after: workingTree, before: baseTree, path: path),
                deleted: deleted,
                // A deleted file is reached through the documents the base's tree held.
                recordedCanariesReaching: path => ((Reachable(path: path) && recordedReachedBy.Value.TryGetValue(key: path, value: out var reaching))
                    ? reaching
                    : none)
            );
        } catch (RevisionExportRefusedException exception) {
            error = exception.Message;

            return false;
        }

        return true;
    }

    /// <summary>The documentation check's printed and executed arguments: the whole corpus, since a change to code can
    /// break a citation in any page.</summary>
    public static readonly string[] DocsCheckArguments = ["docs", "check"];

    // The independent build restores its own solution. Promote MSBuild warnings as well as compiler warnings.
    internal static readonly string[] VNextBuildArguments = ["build", $"{AffectedSelection.VNextRoot}/vNext.slnx", "-c", CliOptions.DefaultConfiguration, "-warnaserror", CliOptions.NoNodeReuse];
    internal static readonly string[] VNextLawArguments = ["run", "--project", $"{AffectedSelection.VNextRoot}/bootstrap/Laws", "-c", CliOptions.DefaultConfiguration, "--no-build"];

    /// <summary>The strict manifest check's printed and executed arguments: <c>puck test --plan</c> loads every named
    /// canary strictly and boots nothing.</summary>
    /// <param name="directories">The canary directories, repository-relative.</param>
    /// <returns>The arguments.</returns>
    public static string[] CanaryCheckArguments(IReadOnlyList<string> directories) => ["test", "--plan", .. directories];
    /// <summary>Resolves the base a plan compares against: <paramref name="since"/> as given, or with
    /// <paramref name="mergeBase"/> the merge base of <c>HEAD</c> and that revision, so commits the target gained after
    /// the branch left it never count as the branch's change.</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <param name="since">The base revision, or <see langword="null"/> for <c>HEAD</c>.</param>
    /// <param name="mergeBase">The revision to take the merge base with, or <see langword="null"/>.</param>
    /// <param name="resolved">The base to compare against.</param>
    /// <param name="error">Why no base could be resolved, or empty.</param>
    /// <returns><see langword="true"/> when a base was resolved.</returns>
    public static bool TryResolveBase(string repositoryRoot, string? since, string? mergeBase, out string resolved, out string error) {
        resolved = (since ?? "HEAD");
        error = string.Empty;

        if (mergeBase is null) {
            return true;
        }

        if (since is not null) {
            error = "--since and --merge-base each name the base; pass one.";

            return false;
        }

        if (!CliGit.TryMergeBase(first: "HEAD", mergeBase: out resolved, repository: repositoryRoot, second: mergeBase)) {
            error = $"HEAD and '{mergeBase}' have no merge base, or '{mergeBase}' does not resolve.";

            return false;
        }

        return true;
    }
    /// <summary>Writes a plan as the verb prints it: one line per chosen suite (<c>suite</c>), test path (<c>test</c>,
    /// run with <c>puck test</c>) and canary (<c>canary</c>, its directory), then the manifest and documentation checks
    /// and baselines, each check followed by the command the gate runs for it.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="into">The writer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="plan"/> or <paramref name="into"/> is <see langword="null"/>.</exception>
    public static void Describe(AffectedPlan plan, TextWriter into) {
        ArgumentNullException.ThrowIfNull(argument: plan);
        ArgumentNullException.ThrowIfNull(argument: into);

        foreach (var suite in plan.Suites) {
            into.WriteLine(value: $"suite {suite}");
        }
        foreach (var test in plan.Tests) {
            into.WriteLine(value: $"test {test}");
        }
        foreach (var canary in plan.Canaries) {
            into.WriteLine(value: $"canary {canary}");
        }
        foreach (var canary in plan.CanaryChecks) {
            into.WriteLine(value: $"canary-check {canary}");
        }
        if (plan.CanaryChecks.Count > 0) {
            into.WriteLine(value: $"puck {string.Join(separator: ' ', value: CanaryCheckArguments(directories: plan.CanaryChecks))}");
        }
        if (plan.DocsCheck) {
            into.WriteLine(value: "docs-check");
            into.WriteLine(value: $"puck {string.Join(separator: ' ', value: DocsCheckArguments)}");
        }
        if (plan.VNext) {
            into.WriteLine(value: "vnext build");
            into.WriteLine(value: $"dotnet {string.Join(separator: ' ', value: VNextBuildArguments)}");
            into.WriteLine(value: "vnext laws");
            into.WriteLine(value: $"dotnet {string.Join(separator: ' ', value: VNextLawArguments)}");
        }
        foreach (var baseline in plan.Baselines) {
            into.WriteLine(value: $"baseline {baseline.Name}");
            into.WriteLine(value: $"puck {string.Join(separator: ' ', value: baseline.CheckArguments())}");
        }
    }
    /// <summary>Writes a plan as <c>puck affected --json</c> does: one record of what was compared, then one per chosen item
    /// in <see cref="Describe"/>'s order, each its <c>kind</c> (suite, test, canary, canary-check, docs-check,
    /// vnext, baseline), its <c>name</c> and, where the gate runs a command for it, that <c>command</c>.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="changed">The changed files the plan was read from.</param>
    /// <param name="against">The revision the working tree was compared against.</param>
    /// <param name="output">The JSON-lines output.</param>
    public static void WriteRecords(AffectedPlan plan, int changed, string against, CliJsonLines output) {
        static System.Text.Json.Nodes.JsonObject Item(string kind, string? name, IEnumerable<string>? command = null, string tool = "puck") => new() {
            ["kind"] = kind,
            ["name"] = name,
            ["command"] = ((command is null) ? null : $"{tool} {string.Join(separator: ' ', values: command)}"),
        };

        output.Write(record: new System.Text.Json.Nodes.JsonObject { ["changed"] = changed, ["against"] = against, ["everything"] = plan.Everything });
        foreach (var suite in plan.Suites) { output.Write(record: Item(kind: "suite", name: suite)); }
        foreach (var test in plan.Tests) { output.Write(record: Item(command: ["test", test], kind: "test", name: test)); }
        foreach (var canary in plan.Canaries) { output.Write(record: Item(command: ["test", canary], kind: "canary", name: canary)); }
        foreach (var canary in plan.CanaryChecks) { output.Write(record: Item(kind: "canary-check", name: canary, command: CanaryCheckArguments(directories: plan.CanaryChecks))); }
        if (plan.DocsCheck) { output.Write(record: Item(command: DocsCheckArguments, kind: "docs-check", name: null)); }
        if (plan.VNext) {
            output.Write(record: Item(command: VNextBuildArguments, kind: "vnext", name: "build", tool: "dotnet"));
            output.Write(record: Item(command: VNextLawArguments, kind: "vnext", name: "laws", tool: "dotnet"));
        }
        foreach (var baseline in plan.Baselines) { output.Write(record: Item(kind: "baseline", name: baseline.Name, command: baseline.CheckArguments())); }
    }

    private static int Run(string? since, string? mergeBase, bool json) {
        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)) {
            return CliExit.Refuse(verb: Verb, what: Environment.CurrentDirectory, why: "is not inside the Puck repository.");
        }
        if (!TryResolveBase(error: out var baseError, mergeBase: mergeBase, repositoryRoot: repositoryRoot, resolved: out var resolved, since: since)) {
            return CliExit.Refuse(verb: Verb, what: (mergeBase ?? (since ?? "HEAD")), why: baseError);
        }
        if (!TryPlan(changed: out var changed, error: out var error, plan: out var plan, repositoryRoot: repositoryRoot, since: resolved)) {
            return CliExit.Refuse(verb: Verb, what: resolved, why: error);
        }

        using var records = CliJsonLines.Open(json: json);

        Console.Out.WriteLine(value: ((mergeBase is null)
            ? $"affected: {changed.Count} changed file(s) against {resolved}."
            : $"affected: {changed.Count} changed file(s) against {resolved[..12]}, the merge base of HEAD and {mergeBase}."));
        if (plan!.Everything) {
            Console.Out.WriteLine(value: "affected: build infrastructure changed, which reaches every suite.");
        }
        if (records is null) {
            Describe(into: Console.Out, plan: plan);
        } else {
            WriteRecords(against: resolved, changed: changed.Count, output: records, plan: plan);
        }

        return CliExit.Success;
    }

    /// <summary>Creates <c>--merge-base</c>, the revision whose merge base with <c>HEAD</c> a change is read against;
    /// <c>puck affected</c> and <c>puck gate</c> share it.</summary>
    /// <param name="description">What the verb compares against the merge base.</param>
    /// <returns>The option.</returns>
    internal static Option<string> MergeBase(string description) => new(name: "--merge-base") { Description = description };

    /// <summary>Creates <c>puck affected</c>.</summary>
    /// <returns>The command.</returns>
    public static Command Create() {
        var sinceOption = new Option<string>(name: "--since") { Description = "The base revision the working tree is compared against (default: HEAD, so only uncommitted changes)." };
        var mergeBaseOption = MergeBase(description: "Compare the working tree against the merge base of HEAD and this revision, so what the target gained after the branch left it is not the branch's change. Excludes --since.");
        var jsonOption = CliOptions.Json(description: "Write the plan as one JSON object per line: what was compared (changed, against, everything), then each chosen item's kind, name and gate command; every text line goes to standard error.");
        var command = new Command(
            description: "Say what a change reaches (suites, test paths, canaries, baselines, docs check, vNext), as text or --json; plan only.",
            name: Verb
        ) { sinceOption, mergeBaseOption, jsonOption };

        CliOptions.Exclusive(command, sinceOption, mergeBaseOption);
        command.Detail(detail: """
              Changed files are the working tree against --since (or against the merge base of HEAD and
              --merge-base), staged or not, plus untracked files. The plan names, one line each:

                suite <name>         a test suite whose project, or a project it references, owns a changed file
                test <path>          a changed .puck source declaring test blocks, a changed disclosure fixture,
                                     or the fixture beside a changed .puck world, run with puck test <path>
                canary <directory>   a canary whose manifest, directory or documents reach a changed file, or
                                     every canary when a project the World is built from changed
                canary-check <dir>   a manifest edit confined to its title and binding, checked by
                                     puck test --plan <dir...>, which loads it strictly and boots nothing
                docs-check           a changed documentation page, non-trivia C# under src/ or tests/, or a
                                     deleted file outside experimental/, checked by puck docs check
                vnext build          any change under experimental/vNext/ builds its independent solution
                vnext laws           run its laws on that build
                baseline <artifact>  a baseline whose owning suite or declared inputs a change reaches, checked by
                                     puck generate <artifact> --check

              Only vNext is active under experimental/. In the root tree, build infrastructure reaches every
              suite. Trivia-only C# edits and shipped worlds that compile to the same document reach nothing
              they would execute. docs/reference/cli.md#puck-affectedthe-checks-a-change-needs
              states every selection rule. puck gate runs the plan; affected runs nothing.

              Exit codes: 0 planned, 2 refused (no repository, a base that does not resolve, git or a manifest
              that cannot be read).
            """);
        command.SetAction(action: parseResult => Run(
            json: parseResult.GetValue(option: jsonOption),
            mergeBase: parseResult.GetValue(option: mergeBaseOption),
            since: parseResult.GetValue(option: sinceOption)
        ));

        return command;
    }
}
