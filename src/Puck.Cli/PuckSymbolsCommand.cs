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

internal static class PuckSymbolsCommand {
    public static Command Create(bool declarationsOnly) {
        var document = new Argument<string>(name: "document") { Description = "The .puck source whose scope supplies the symbol." };
        var name = new Argument<string>(name: "name") { Description = "The exact name, including any import alias." };
        var root = new Option<string?>(name: "--root") { Description = "Look for importers here. Defaults to the source's checkout or, outside Git, its directory." };
        var exclude = new Option<string[]>(name: "--not") { Description = "Exclude importer files matching this glob (repeatable)." };
        var json = new Option<bool>(name: "--json") { Description = "Write one JSON object per location." };
        var quiet = new Option<bool>(name: "--quiet") { Description = "Report the verdict by exit code alone." };
        var command = new Command(name: "puck", description: (declarationsOnly
            ? "Find where a name in a .puck source's scope was declared."
            : "Find a .puck declaration and its authored uses across imports and importers.")) {
            document, name, json, quiet,
        };
        if (!declarationsOnly) {
            command.Options.Add(item: root);
            command.Options.Add(item: exclude);
        }
        command.SetAction(action: parse => Execute(
            declarationsOnly: declarationsOnly,
            exclude: (declarationsOnly ? [] : (parse.GetValue(option: exclude) ?? [])),
            json: parse.GetValue(option: json),
            name: parse.GetRequiredValue(argument: name),
            path: parse.GetRequiredValue(argument: document),
            quiet: parse.GetValue(option: quiet),
            root: (declarationsOnly ? null : parse.GetValue(option: root))
        ));
        return command;
    }

    private static int Execute(string path, string name, bool declarationsOnly, string? root, string[] exclude, bool json, bool quiet) {
        var verb = (declarationsOnly ? "declarations puck" : "references puck");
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
                return CliExit.Refuse(verb: verb, what: path, why: Diagnostic.Summarize(diagnostics: parsed.Diagnostics, filePath: path));
            }
            var diagnostics = new DiagnosticBag();
            var expanded = ModuleResolver.ImportModules(budget: new(), diagnostics: diagnostics, parsed: out _, rootDoc: document, rootPath: fullPath, sources: PuckSourceTable.Shared, vocabulary: vocabulary);
            if (expanded is null) {
                return CliExit.Refuse(verb: verb, what: path, why: Diagnostic.Summarize(diagnostics: diagnostics, filePath: path));
            }

            var symbols = new DocumentSymbols(document: expanded, path: fullPath, vocabulary: vocabulary);
            definitions.UnionWith(other: symbols.Definitions(name: name).Select(selector: Normalize));
            var prototypes = (definitions.Count == 0) && (vocabulary is WorldDocumentVocabulary);
            if (prototypes) {
                WorldPrototypeSymbols.Visit(path: fullPath, declare: DefinePrototype, reference: (declarationsOnly ? null : Use), diagnostics: diagnostics);
                if (diagnostics.HasErrors) {
                    return CliExit.Refuse(verb: verb, what: path, why: Diagnostic.Summarize(diagnostics: diagnostics, filePath: path));
                }
            } else if (!declarationsOnly && (definitions.Count > 0)) {
                symbols.VisitReferences(visit: Use);
            }

            if (!declarationsOnly && (definitions.Count > 0)) {
                var directory = Path.GetDirectoryName(path: fullPath)!;
                var searchRoot = (root ?? RepositoryPaths.FindRootAbove(start: directory) ?? directory);
                var candidates = FileWalk.Enumerate(
                    verb: verb, roots: [searchRoot], extension: ".puck", include: [],
                    exclude: [.. exclude.Select(selector: static glob => new CliGlob(glob: glob))]
                );
                if (candidates is null) { return CliExit.Refused; }

                var authoredName = QualifiedName.Parse(text: name).Last;
                foreach (var candidate in candidates) {
                    if (PuckPaths.Comparer.Equals(x: fullPath, y: candidate)) { continue; }
                    var text = File.ReadAllText(path: candidate);
                    var dialect = CliVocabularyResolver.Instance.Resolve(source: text);
                    if (prototypes) {
                        if (dialect is WorldDocumentVocabulary) {
                            WorldPrototypeSymbols.Visit(path: candidate, declare: static (_, _) => { }, reference: Use);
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
            return CliExit.Refuse(verb: verb, what: path, why: error.Message);
        }

        var records = new List<AnalysisRecord>();
        foreach (var definition in Ordered(values: definitions)) {
            records.Add(item: Record(site: definition, relation: "decl"));
            if (uses.TryGetValue(key: definition, value: out var sites)) {
                records.AddRange(collection: Ordered(values: sites).Select(selector: site => Record(site: site, relation: "ref")));
            }
        }
        return AnalysisEmitter.Emit(records: records, json: json, quiet: quiet);

        void DefinePrototype(string effectiveName, DocumentSymbolSite site) {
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
