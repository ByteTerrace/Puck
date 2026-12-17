using System.CommandLine;
using System.Text.RegularExpressions;

using Puck.Cli.Source;

namespace Puck.Cli.Analysis;

// The `puck declarations` verb: a declaration inventory read straight off the parsed syntax, with no build and
// no restore. It answers structure questions — what is declared, where, with what base list or attribute
// — and it is the tier that can see files no project compiles. Exit 0 when anything was found, 1 when
// nothing was, 2 on a usage error.
public static partial class DeclarationsCommand {
    [GeneratedRegex(pattern: "\\A[A-Za-z_][A-Za-z0-9_]*\\z")]
    private static partial Regex BareIdentifier();

    /// <summary>Reads the same syntax-backed type inventory as the declaration verb for callers selecting a project.
    /// Comments and string literals cannot declare a type.</summary>
    /// <param name="files">The source files to parse.</param>
    /// <param name="relativeTo">The base of returned file paths.</param>
    /// <returns>Each declared type's source path and simple name.</returns>
    public static IReadOnlyList<(string Path, string Name)> ReadTypes(IReadOnlyList<string> files, string relativeTo) {
        var options = new DeclarationsOptions {
            Attribute = null,
            Base = null,
            Exclude = [],
            Include = [],
            Json = false,
            Kinds = AnalysisKinds.TypeKinds,
            Members = false,
            Name = null,
            Quiet = false,
            Roots = [],
        };

        return [.. DeclarationsWalker.Collect(corpus: SourceCorpus.Parse(files: files, relativeTo: relativeTo), options: options)
            .Select(selector: static record => (record.Path, record.SimpleName!))];
    }

    private static int Run(
        string? attribute,
        string? baseFragment,
        bool contains,
        string[] exclude,
        bool ignoreCase,
        string[] include,
        bool json,
        string? kind,
        bool members,
        string? name,
        bool quiet,
        string[] roots) {
        if (AnalysisKinds.Parse(absent: AnalysisKinds.TypeKinds, namespaces: false, raw: kind, verb: "declarations") is not { } kinds) {
            return CliExit.Refused;
        }

        var options = new DeclarationsOptions {
            Attribute = attribute,
            Base = baseFragment,
            Contains = contains,
            Exclude = [.. exclude.Select(selector: static glob => new CliGlob(glob: glob))],
            IgnoreCase = ignoreCase,
            Include = [.. include.Select(selector: static glob => new CliGlob(glob: glob))],
            Json = json,
            Kinds = kinds,
            Members = members,
            Name = name,
            Quiet = quiet,
            Roots = roots,
        };

        var files = FileWalk.Enumerate(
            verb: "declarations",
            roots: options.Roots,
            include: options.Include,
            exclude: options.Exclude,
            extension: ".cs",
            onMissing: missing => {
                if ((name is null) && BareIdentifier().IsMatch(input: missing)) {
                    Console.Error.WriteLine(value: $"declarations: no such file or directory: {missing}. Paths are positional; to filter by symbol name, run 'puck declarations --name {missing}'.");
                } else {
                    Console.Error.WriteLine(value: $"declarations: no such file or directory: {CliPaths.ToDisplay(fullPath: Path.GetFullPath(path: missing))}");
                }
            }
        );

        if (files is null) {
            return CliExit.Refused;
        }

        var corpus = SourceCorpus.Parse(
            files: files,
            relativeTo: Directory.GetCurrentDirectory()
        );

        return AnalysisEmitter.Emit(
            records: DeclarationsWalker.Collect(
                corpus: corpus,
                options: options
            ),
            json: options.Json,
            quiet: options.Quiet
        );
    }

    public static Command Create() {
        var attributeOption = new Option<string?>(name: "--attribute") { Description = "Keep declarations carrying an attribute whose name contains this fragment (ordinal)." };
        var baseOption = new Option<string?>(name: "--base") { Description = "Keep declarations whose base list contains this fragment (ordinal); types only." };
        var containsOption = new Option<bool>(name: "--contains") { Description = "Treat --name as a substring of the declared name rather than the exact simple name." };
        var excludeOption = new Option<string[]>(name: "--not") { DefaultValueFactory = static _ => [], Description = "Exclude glob (repeatable; a glob with no '/' matches a file OR directory basename)." };
        var ignoreCaseOption = new Option<bool>(name: "--ignore-case") { Description = "Match --name case-insensitively." };
        var includeOption = new Option<string[]>(name: "--glob") { DefaultValueFactory = static _ => [], Description = "Include glob (repeatable; a glob with no '/' matches the basename)." };
        var jsonOption = CliOptions.Json();
        var kindOption = new Option<string?>(name: "--kind") { Description = $"Comma-separated kinds, as references takes them: {AnalysisKinds.Known(namespaces: false)}; type and member name every kind of each. Absent means type." };
        var membersOption = new Option<bool>(name: "--members") { Description = "List members inside each type (implied by a member --kind)." };
        var nameOption = new Option<string?>(name: "--name") { Description = "Keep declarations whose simple name is exactly this (ordinal), as references matches its name." };
        var quietOption = new Option<bool>(name: "--quiet") { Description = "Print nothing; report the verdict in the exit code alone." };
        var rootsArgument = new Argument<string[]>(name: "path") {
            Arity = ArgumentArity.ZeroOrMore,
            DefaultValueFactory = static _ => ["."],
            Description = "Roots to walk; the working directory when none is given.",
        };
        var command = new Command(
            description: "List the C# declarations under a tree, read off the parsed syntax with no build.",
            name: "declarations"
        ) {
            rootsArgument,
            attributeOption,
            baseOption,
            containsOption,
            excludeOption,
            ignoreCaseOption,
            includeOption,
            jsonOption,
            kindOption,
            membersOption,
            nameOption,
            quietOption,
        };

        CliOptions.Exclusive(command, jsonOption, quietOption);
        _ = command.HintOption(hint: "Exact simple-name matching is the default for '--name'; drop '--exact' (pass '--contains' for substring match).", foreignOptions: "--exact");
        _ = command.HintOption(hint: "Use '--name <symbol>' (add '--contains' for substring match).", foreignOptions: ["--symbol", "--filter"]);
        _ = command.HintOption(hint: "Declarations has no result cap. Drop the option and its count.", foreignOptions: ["-M", "--limit"]);
        _ = command.HintOption(hint: "Pass paths positionally: 'puck declarations [path...] --name <symbol>'.", foreignOptions: ["-p", "--path", "--paths"]);
        _ = command.Examples(
            "puck declarations src/Puck.World.Schema --name WorldPlacement",
            "puck declarations --name World --contains --kind class"
        );
        command.Validators.Add(item: result => {
            if ((result.GetResult(option: nameOption) is not { Implicit: false }) && ((result.GetResult(option: containsOption) is { Implicit: false }) || (result.GetResult(option: ignoreCaseOption) is { Implicit: false }))) {
                result.AddError(errorMessage: "--contains and --ignore-case say how --name matches and require --name.");
            }
        });
        command.Detail(detail: $"""
            Output is `path:line:col decl <kind> <qualified name>[ : <base list>]`, sorted by
            path then position. Both record forms report the kind `record`. {FileWalk.WalkSummary}

            --name, --contains, --ignore-case and --kind take what `puck references` takes, so a
            query moves between the two tiers unchanged (references alone takes `namespace`).

            This tier reads syntax, not symbols: it sees every .cs file on disk, including the
            ones no project compiles, but it matches names rather than resolving them. Use
            `puck references` for who-uses-what, and for documentation `cref` uses.

            Exit codes: 0 found, 1 nothing found, 2 usage error.
            """);
        command.SetAction(action: parseResult => Run(
            attribute: parseResult.GetValue(option: attributeOption),
            baseFragment: parseResult.GetValue(option: baseOption),
            contains: parseResult.GetValue(option: containsOption),
            exclude: parseResult.GetRequiredValue(option: excludeOption),
            ignoreCase: parseResult.GetValue(option: ignoreCaseOption),
            include: parseResult.GetRequiredValue(option: includeOption),
            json: parseResult.GetValue(option: jsonOption),
            kind: parseResult.GetValue(option: kindOption),
            members: parseResult.GetValue(option: membersOption),
            name: parseResult.GetValue(option: nameOption),
            quiet: parseResult.GetValue(option: quietOption),
            roots: parseResult.GetRequiredValue(argument: rootsArgument)
        ));

        return command;
    }
}
