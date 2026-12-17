using System.CommandLine;

namespace Puck.Cli.Analysis;

// The `puck references` verb: the semantic tier, answered by ReferencesSearch through CodeQueries. Exit 0 when a
// declaration matched, 1 when none did, 2 on a usage error, a path given for a name, or projects that did not load.
public static class ReferencesCommand {
    private const string Verb = "references";

    private static async Task<int> RunAsync(string name, string? kind, string? projectPath, string? solutionPath, string configuration, bool allowPartial, bool inProcess, bool quiet, Func<IReadOnlySet<string>, ReferencesQuery> query, CancellationToken cancellationToken) {
        var start = Directory.GetCurrentDirectory();

        if (CodeQueries.RefusePath(name: name, start: start, verb: Verb) is { } path) { return CodeAnswer.Refuse(message: path).Write(quiet: quiet, verb: Verb); }
        if (AnalysisKinds.Parse(absent: AnalysisKinds.TypeKinds.Concat(second: AnalysisKinds.MemberKinds).ToHashSet(comparer: StringComparer.Ordinal), namespaces: true, raw: kind, verb: Verb) is not { } kinds) { return CliExit.Refused; }
        if (CodeQueries.Choose(project: projectPath, refusal: out var refusal, solution: solutionPath, start: start) is not { } target) { return CodeAnswer.Refuse(message: refusal).Write(quiet: quiet, verb: Verb); }
        return (await CodeQueries.AskAsync(cancellationToken: cancellationToken, inProcess: inProcess, query: new CodeQuery(AllowPartial: allowPartial, Base: start, Configuration: configuration, Solution: target.Path) {
            Project = target.Project,
            References = query(arg: kinds),
        })).Write(quiet: quiet, verb: Verb);
    }

    public static Command Create() {
        var allowPartialOption = new Option<bool>(name: "--allow-partial") { Description = "Report anyway after a workspace load failure, accepting an incomplete answer." };
        var configurationOption = CliOptions.Configuration(description: "The build configuration the design-time load runs under.");
        var containingOption = new Option<string?>(name: "--containing") { Description = "Keep declarations whose display string contains this fragment (ordinal)." };
        var containsOption = new Option<bool>(name: "--contains") { Description = "Treat the name as a substring rather than an exact simple name; source-only, so it refuses --metadata." };
        var ignoreCaseOption = new Option<bool>(name: "--ignore-case") { Description = "Match the name case-insensitively." };
        var inProcessOption = CodeQueries.InProcessOption();
        var jsonOption = CliOptions.Json();
        var kindOption = new Option<string?>(name: "--kind") { Description = $"Comma-separated kinds, as declarations takes them: {AnalysisKinds.Known(namespaces: true)}; type and member name every kind of each. Absent means type,member." };
        var metadataOption = new Option<bool>(name: "--metadata") { Description = "Also match declarations from referenced assemblies." };
        var nameArgument = CliOptions.NameArgument(description: "The simple symbol name to resolve.", name: "name");
        var noDocOption = new Option<bool>(name: "--no-doc") { Description = "Drop locations inside documentation trivia." };
        var projectOption = new Option<string?>(name: "--project") { Description = "Load one project instead of a solution, which narrows the closure." };
        var quietOption = new Option<bool>(name: "--quiet") { Description = "Print nothing; report the verdict in the exit code alone." };
        var relationOption = new Option<string>(name: "--relation") {
            DefaultValueFactory = static _ => "ref",
            Description = "What to report about each matched declaration: ref, its references solution-wide; decl, the declaration alone; impl, implementations of an interface or interface member; override, overrides of a virtual or abstract member; derived, derived types.",
        };
        var solutionOption = new Option<string?>(name: "--solution") { Description = "The solution to load; absent, the nearest .slnx walking up from the working directory." };
        var strictOption = new Option<bool>(name: "--strict") { Description = "Keep only locations whose group definition is the queried symbol." };
        var command = new Command(
            description: "Find the references to a C# symbol across the solution the compiler loads.",
            name: "references"
        ) {
            nameArgument,
            allowPartialOption,
            configurationOption,
            containingOption,
            containsOption,
            ignoreCaseOption,
            inProcessOption,
            jsonOption,
            kindOption,
            metadataOption,
            noDocOption,
            projectOption,
            quietOption,
            relationOption,
            solutionOption,
            strictOption,
        };

        relationOption.AcceptOnlyFromAmong(values: [.. Enum.GetNames<ReferencesRelation>().Select(selector: static relation => relation.ToLowerInvariant()).Order(comparer: StringComparer.Ordinal)]);
        CliOptions.Exclusive(command, projectOption, solutionOption);
        CliOptions.Exclusive(command, jsonOption, quietOption);
        _ = command.HintOption(hint: "Pass the symbol name positionally, as in 'puck references WorldPlacement'. To narrow the scope, add '--project <file.csproj>'.", foreignOptions: ["--symbol", "--name"]);
        _ = command.HintOption(hint: "References has no result cap. Drop the option and its count.", foreignOptions: ["-M", "--limit"]);
        _ = command.HintOption(hint: "references has no count mode; pass '--json' to process records.", foreignOptions: "--count");
        _ = command.Examples(
            "puck references FileWalk --project src/Puck.Cli.Source/Puck.Cli.Source.csproj --no-doc",
            "puck references WorldPlacement --kind type"
        );
        command.Detail(detail: """
            Output is `path:line:col <relation> <kind> <resolved definition>`, grouped by
            definition and sorted by position within a group: each matched declaration's `decl`
            lines, then the --relation's own (`ref`, `impl`, `override` or `derived`). The kinds
            are the ones --kind takes, shared with `puck declarations`. The symbol on a `ref` line is the
            definition the compiler resolved, which is not always the one queried: constructing
            a type reports under its constructor, and an interface-dispatched call reports under
            the interface. `<see cref="..."/>` targets are ordinary references; pass --no-doc
            for dead-code work.

            This tier sees only what the project system compiles. Files removed from compilation
            and files in no project are invisible to it; `puck search` and `puck declarations`
            see them. Reading the projects needs the solution restored, not built. One process per
            checkout keeps them compiled between questions (`puck analysis --help`).

            Standard error names the projects and the state of the sources the answer describes.
            Exit codes: 0 a declaration matched, 1 none did, 2 usage error or projects that did not
            load.
            """);
        command.Validators.Add(item: result => {
            if (result.GetValue(option: containsOption) && result.GetValue(option: metadataOption)) { result.AddError(errorMessage: "--contains is source-only; drop --metadata or spell the name exactly."); }
        });
        command.SetAction(action: (parseResult, cancellationToken) => RunAsync(
            allowPartial: parseResult.GetValue(option: allowPartialOption),
            cancellationToken: cancellationToken,
            configuration: parseResult.GetRequiredValue(option: configurationOption),
            inProcess: parseResult.GetValue(option: inProcessOption),
            kind: parseResult.GetValue(option: kindOption),
            name: parseResult.GetRequiredValue(argument: nameArgument),
            projectPath: parseResult.GetValue(option: projectOption),
            query: kinds => new ReferencesQuery {
                Containing = parseResult.GetValue(option: containingOption),
                Contains = parseResult.GetValue(option: containsOption),
                IgnoreCase = parseResult.GetValue(option: ignoreCaseOption),
                Json = parseResult.GetValue(option: jsonOption),
                Kinds = kinds,
                Metadata = parseResult.GetValue(option: metadataOption),
                Name = parseResult.GetRequiredValue(argument: nameArgument),
                NoDoc = parseResult.GetValue(option: noDocOption),
                Relation = Enum.Parse<ReferencesRelation>(ignoreCase: true, value: parseResult.GetRequiredValue(option: relationOption)),
                Strict = parseResult.GetValue(option: strictOption),
            },
            quiet: parseResult.GetValue(option: quietOption),
            solutionPath: parseResult.GetValue(option: solutionOption)
        ));

        return command;
    }
}
