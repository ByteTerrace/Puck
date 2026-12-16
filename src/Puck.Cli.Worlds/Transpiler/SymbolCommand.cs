using System.CommandLine;
using Puck.Cli.Analysis;
using Puck.Cli.Format;
using Puck.Cli.Source;
using Puck.Transpiler.Modules;
using Puck.World.Transpiler.Validation;

namespace Puck.Cli.Transpiler;

// The `puck symbol` verb: where a name in a .puck source's scope was declared, and with --uses every authored use of
// that declaration across the source, its imports and the sources that import it. The C# verbs `puck declarations`
// and `puck references` answer the same questions of C# code.
internal static class SymbolCommand {
    private const string Verb = "symbol";

    public static Command Create() {
        var document = new Argument<string>(name: "source") { Description = "The .puck source whose scope supplies the symbol." };
        var name = new Argument<string>(name: "name") { Description = "The exact name, including any import alias." };
        var uses = new Option<bool>(name: "--uses") { Description = "Also list every authored use of the declaration, in the source, its imports and the sources that import it." };
        var root = new Option<string?>(name: "--root") { Description = "With --uses, look for importers here. Defaults to the source's checkout or, outside Git, its directory." };
        var exclude = new Option<string[]>(name: "--not") { DefaultValueFactory = static _ => [], Description = "With --uses, exclude importer files matching this glob (repeatable)." };
        var json = CliOptions.Json(description: "Write one JSON object per location.");
        var quiet = new Option<bool>(name: "--quiet") { Description = "Print nothing; report the verdict in the exit code alone." };
        var command = new Command(name: Verb, description: "Find where a name in a .puck source's scope was declared, and with --uses its authored uses.") {
            document, name, uses, root, exclude, json, quiet,
        };

        CliOptions.Exclusive(command, json, quiet);
        command.Validators.Add(item: result => {
            if ((result.GetResult(option: uses) is not { Implicit: false }) && ((result.GetResult(option: root) is { Implicit: false }) || (result.GetResult(option: exclude) is { Implicit: false }))) {
                result.AddError(errorMessage: "--root and --not choose where importers are searched and require --uses.");
            }
        });
        command.Detail(detail: """
            Output is `path:line:col decl <kind> <name>` for each declaration the name resolves to in the source's
            scope, followed with --uses by `path:line:col ref <kind> <name>` for each authored use of it. A name no
            declaration in scope carries is looked up as a state row or prototype id of a world source.

            Exit codes: 0 found, 1 nothing found, 2 a source that does not parse or resolve its imports.
            """);
        command.SetAction(action: parse => Execute(
            withUses: parse.GetValue(option: uses),
            exclude: parse.GetRequiredValue(option: exclude),
            json: parse.GetValue(option: json),
            name: parse.GetRequiredValue(argument: name),
            path: parse.GetRequiredValue(argument: document),
            quiet: parse.GetValue(option: quiet),
            root: parse.GetValue(option: root)
        ));
        return command;
    }

    private static int Execute(string path, string name, bool withUses, string? root, string[] exclude, bool json, bool quiet) {
        var fullPath = Path.GetFullPath(path: path);
        DocumentSymbolUses found;

        try {
            IEnumerable<string>? importers = null;

            if (withUses) {
                var directory = Path.GetDirectoryName(path: fullPath)!;
                var searchRoot = (root ?? RepositoryPaths.FindRootAbove(start: directory) ?? directory);

                importers = FileWalk.Enumerate(
                    verb: Verb, roots: [searchRoot], extension: ".puck", include: [],
                    exclude: [.. exclude.Select(selector: static glob => new CliGlob(glob: glob))]
                );
                if (importers is null) { return CliExit.Refused; }
            }
            found = DocumentSymbolUses.Find(
                importers: importers,
                name: name,
                path: fullPath,
                read: static candidate => File.ReadAllText(path: candidate),
                source: File.ReadAllText(path: fullPath),
                vocabularyFor: static text => CliVocabularyResolver.Instance.Resolve(source: text));
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) {
            return CliExit.Refuse(verb: Verb, what: path, why: error.Message);
        }
        if (found.Refusal is { } refusal) { return CliExit.Refuse(verb: Verb, what: path, why: refusal); }

        var records = new List<AnalysisRecord>();
        foreach (var definition in Ordered(values: found.Definitions)) {
            records.Add(item: Record(site: definition, relation: "decl"));
            if (found.Uses.TryGetValue(key: definition, value: out var sites)) {
                records.AddRange(collection: Ordered(values: sites.Select(selector: static site => site with { Span = site.Span with { Length = 0 }, NameSpan = null }).Distinct()).Select(selector: site => Record(site: site, relation: "ref")));
            }
        }
        return AnalysisEmitter.Emit(records: records, json: json, quiet: quiet);

        AnalysisRecord Record(DocumentSymbolSite site, string relation) => new(
            Path: CliPaths.ToDisplay(fullPath: site.Path), Line: site.Span.Line, Column: site.Span.Column, Relation: relation, Kind: site.Kind, Name: name, Detail: null
        );
    }

    private static IOrderedEnumerable<DocumentSymbolSite> Ordered(IEnumerable<DocumentSymbolSite> values) =>
        values.OrderBy(keySelector: static site => site.Path, comparer: StringComparer.Ordinal)
            .ThenBy(keySelector: static site => site.Span.Offset)
            .ThenBy(keySelector: static site => site.Kind, comparer: StringComparer.Ordinal);
}
