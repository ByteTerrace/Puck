using System.CommandLine;
using Puck.Abstractions;
using Puck.Assets;
using Puck.Cli.Format;
using Puck.Cli.Source;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Modules;
using Puck.Transpiler.Parsing;
using Puck.World.Transpiler.Lowering;
using Puck.World.Transpiler.Validation;

namespace Puck.Cli.Analysis;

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
        var definitions = new HashSet<DocumentSymbolSite>();
        var uses = new Dictionary<DocumentSymbolSite, HashSet<DocumentSymbolSite>>();
        var files = new Dictionary<string, string>(comparer: PuckPaths.Comparer);

        try {
            using var pass = CompileInputs.Pass();
            var source = File.ReadAllText(path: fullPath);
            var vocabulary = CliVocabularyResolver.Instance.Resolve(source: source);
            var parsed = PuckParser.ParseDocumentWithDiagnostics(source: source, vocabulary: vocabulary);
            if (parsed.Diagnostics.HasErrors || (parsed.Value is not { } document)) {
                return CliExit.Refuse(verb: Verb, what: path, why: Diagnostic.Summarize(diagnostics: parsed.Diagnostics, filePath: path));
            }
            var diagnostics = new DiagnosticBag();
            var expanded = ModuleResolver.ImportModules(budget: new(), diagnostics: diagnostics, parsed: out _, rootDoc: document, rootPath: fullPath, sources: PuckSourceTable.Shared, vocabulary: vocabulary);
            if ((expanded is null) || diagnostics.HasErrors) {
                return CliExit.Refuse(verb: Verb, what: path, why: Diagnostic.Summarize(diagnostics: diagnostics, filePath: path));
            }

            var symbols = new DocumentSymbols(document: expanded, path: fullPath, vocabulary: vocabulary);
            definitions.UnionWith(other: symbols.Definitions(name: name).Select(selector: Normalize));
            var worldSymbols = (definitions.Count == 0) && (vocabulary is WorldDocumentVocabulary);
            if (worldSymbols) {
                WorldDocumentSymbols.Visit(path: fullPath, declare: DefineWorldSymbol, reference: (withUses ? Use : null), diagnostics: diagnostics);
                if (diagnostics.HasErrors) {
                    return CliExit.Refuse(verb: Verb, what: path, why: Diagnostic.Summarize(diagnostics: diagnostics, filePath: path));
                }
            } else if (withUses && (definitions.Count > 0)) {
                symbols.VisitReferences(visit: Use);
            }

            if (withUses && (definitions.Count > 0)) {
                var directory = Path.GetDirectoryName(path: fullPath)!;
                var searchRoot = (root ?? RepositoryPaths.FindRootAbove(start: directory) ?? directory);
                var candidates = FileWalk.Enumerate(
                    verb: Verb, roots: [searchRoot], extension: ".puck", include: [],
                    exclude: [.. exclude.Select(selector: static glob => new CliGlob(glob: glob))]
                );
                if (candidates is null) { return CliExit.Refused; }

                var authoredName = QualifiedName.Parse(text: name).Last;
                foreach (var candidate in candidates) {
                    if (PuckPaths.Comparer.Equals(x: fullPath, y: candidate)) { continue; }
                    var text = File.ReadAllText(path: candidate);
                    var dialect = CliVocabularyResolver.Instance.Resolve(source: text);
                    if (worldSymbols) {
                        if (dialect is WorldDocumentVocabulary) {
                            WorldDocumentSymbols.Visit(path: candidate, declare: static (_, _) => { }, reference: Use);
                        }
                        continue;
                    }

                    // A qualified imported name still contains the declaration's authored last segment.
                    if (!text.Contains(value: authoredName, comparisonType: StringComparison.Ordinal)) { continue; }
                    var candidateParse = PuckParser.ParseDocumentWithDiagnostics(source: text, vocabulary: dialect);
                    if (candidateParse.Value is not { } tree) { continue; }
                    var imported = ModuleResolver.ImportedDeclarations(rootDoc: tree, rootPath: candidate, sources: PuckSourceTable.Shared, vocabulary: dialect);
                    new DocumentSymbols(document: tree with { Statements = [.. imported, .. tree.Statements] }, path: candidate, vocabulary: dialect).VisitReferences(visit: Use);
                }
            }
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) {
            return CliExit.Refuse(verb: Verb, what: path, why: error.Message);
        }

        var records = new List<AnalysisRecord>();
        foreach (var definition in Ordered(values: definitions)) {
            records.Add(item: Record(site: definition, relation: "decl"));
            if (uses.TryGetValue(key: definition, value: out var sites)) {
                records.AddRange(collection: Ordered(values: sites).Select(selector: site => Record(site: site, relation: "ref")));
            }
        }
        return AnalysisEmitter.Emit(records: records, json: json, quiet: quiet);

        void DefineWorldSymbol(string effectiveName, DocumentSymbolSite site) {
            if (effectiveName == name) { definitions.Add(item: Normalize(site: site)); }
        }

        void Use(DocumentSymbolSite definition, DocumentSymbolSite site) {
            definition = Normalize(site: definition);
            if (!definitions.Contains(item: definition)) { return; }
            if (!uses.TryGetValue(key: definition, value: out var sites)) {
                uses.Add(key: definition, value: (sites = []));
            }
            sites.Add(item: Normalize(site: site));
        }

        DocumentSymbolSite Normalize(DocumentSymbolSite site) {
            // Keep all spellings of a path on the same declaration identity, including differing case on Windows.
            var normalized = PuckPaths.Normalize(path: site.Path);
            if (!files.TryGetValue(key: normalized, value: out var first)) {
                files.Add(key: normalized, value: (first = normalized));
            }
            return (site with { Path = first, Span = (site.Span with { Length = 0 }) });
        }

        AnalysisRecord Record(DocumentSymbolSite site, string relation) => new(
            Path: CliPaths.ToDisplay(fullPath: site.Path), Line: site.Span.Line, Column: site.Span.Column, Relation: relation, Kind: site.Kind, Name: name, Detail: null
        );
    }

    private static IOrderedEnumerable<DocumentSymbolSite> Ordered(IEnumerable<DocumentSymbolSite> values) =>
        values.OrderBy(keySelector: static site => site.Path, comparer: StringComparer.Ordinal)
            .ThenBy(keySelector: static site => site.Span.Offset)
            .ThenBy(keySelector: static site => site.Kind, comparer: StringComparer.Ordinal);
}
