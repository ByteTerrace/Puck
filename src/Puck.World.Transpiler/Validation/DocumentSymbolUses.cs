using Puck.Abstractions;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Modules;
using Puck.Transpiler.Parsing;
using Puck.World.Transpiler.Lowering;

namespace Puck.World.Transpiler.Validation;

/// <summary>The declarations a name resolves to in one source's scope, and every authored use of each.</summary>
/// <param name="Definitions">The declarations, each site's path in one spelling.</param>
/// <param name="Uses">Each declaration's uses, keyed by the declaration as <see cref="Definitions"/> holds it. A use's span
/// covers the node that names it, which can be wider than the name (a call with its arguments, a runtime expression).</param>
/// <param name="Refusal">Why the source could not be read for its scope, or <see langword="null"/>.</param>
public sealed record DocumentSymbolUses(IReadOnlyCollection<DocumentSymbolSite> Definitions, IReadOnlyDictionary<DocumentSymbolSite, IReadOnlyCollection<DocumentSymbolSite>> Uses, string? Refusal) {
    /// <summary>Finds where a name in a source's scope is declared and, when asked, every use of those declarations across
    /// the source, its imports and the importers given: a template, function or <c>let</c> through the compiler's lexical
    /// scope (<see cref="DocumentSymbols"/>), else a state row or prototype through the composed world
    /// (<see cref="WorldDocumentSymbols"/>). <c>puck symbol</c> and the language server's references and rename read it.</summary>
    /// <param name="path">The source's full path.</param>
    /// <param name="source">The source's text, which may be an editor's unsaved buffer.</param>
    /// <param name="name">The name as the source's scope spells it, qualified for an aliased import.</param>
    /// <param name="vocabularyFor">Resolves the vocabulary a source's text selects.</param>
    /// <param name="read">Reads another source's text (an open buffer or the file), or <see langword="null"/> when it cannot
    /// be read.</param>
    /// <param name="importers">The other sources searched for uses, or <see langword="null"/> to find declarations alone.</param>
    /// <returns>The declarations and their uses, or a refusal.</returns>
    public static DocumentSymbolUses Find(string path, string source, string name, Func<string, IDocumentVocabulary> vocabularyFor, Func<string, string?> read, IEnumerable<string>? importers) {
        var files = new Dictionary<string, string>(comparer: PuckPaths.Comparer);
        var definitions = new HashSet<DocumentSymbolSite>();
        var uses = new Dictionary<DocumentSymbolSite, HashSet<DocumentSymbolSite>>();

        using var pass = Puck.Assets.CompileInputs.Pass();
        var vocabulary = vocabularyFor(source);
        var parsed = PuckParser.ParseDocumentWithDiagnostics(source: source, vocabulary: vocabulary);

        if (parsed.Diagnostics.HasErrors || (parsed.Value is not { } document)) {
            return Refuse(why: Diagnostic.Summarize(diagnostics: parsed.Diagnostics, filePath: path));
        }
        var diagnostics = new DiagnosticBag();
        var expanded = ModuleResolver.ImportModules(budget: new(), diagnostics: diagnostics, parsed: out _, rootDoc: document, rootPath: path, sources: PuckSourceTable.Shared, vocabulary: vocabulary);

        if ((expanded is null) || diagnostics.HasErrors) { return Refuse(why: Diagnostic.Summarize(diagnostics: diagnostics, filePath: path)); }

        var symbols = new DocumentSymbols(document: expanded, path: path, vocabulary: vocabulary);

        definitions.UnionWith(other: symbols.Definitions(name: name).Select(selector: Normalize));
        var worldSymbols = ((definitions.Count == 0) && (vocabulary is WorldDocumentVocabulary));
        var withUses = (importers is not null);

        if (worldSymbols) {
            WorldDocumentSymbols.Visit(path: path, declare: Define, reference: (withUses ? Use : null), diagnostics: diagnostics);
            if (diagnostics.HasErrors) { return Refuse(why: Diagnostic.Summarize(diagnostics: diagnostics, filePath: path)); }
        } else if (withUses && (definitions.Count > 0)) {
            symbols.VisitReferences(visit: Use);
        }
        if (withUses && (definitions.Count > 0)) {
            var authoredName = QualifiedName.Parse(text: name).Last;

            foreach (var candidate in importers!) {
                if (PuckPaths.Comparer.Equals(x: path, y: candidate) || (read(candidate) is not { } text)) { continue; }
                var dialect = vocabularyFor(text);

                if (worldSymbols) {
                    if (dialect is WorldDocumentVocabulary) { WorldDocumentSymbols.Visit(path: candidate, declare: static (_, _) => { }, reference: Use); }
                    continue;
                }
                // A qualified imported name still contains the declaration's authored last segment.
                if (!text.Contains(value: authoredName, comparisonType: StringComparison.Ordinal)) { continue; }
                if (PuckParser.ParseDocumentWithDiagnostics(source: text, vocabulary: dialect).Value is not { } tree) { continue; }
                var imported = ModuleResolver.ImportedDeclarations(rootDoc: tree, rootPath: candidate, sources: PuckSourceTable.Shared, vocabulary: dialect);

                new DocumentSymbols(document: tree with { Statements = [.. imported, .. tree.Statements] }, path: candidate, vocabulary: dialect).VisitReferences(visit: Use);
            }
        }
        return new DocumentSymbolUses(
            Definitions: definitions,
            Refusal: null,
            Uses: uses.ToDictionary(keySelector: static pair => pair.Key, elementSelector: static pair => (IReadOnlyCollection<DocumentSymbolSite>)pair.Value));

        void Define(string effectiveName, DocumentSymbolSite site) {
            if (effectiveName == name) { _ = definitions.Add(item: Normalize(site: site)); }
        }
        void Use(DocumentSymbolSite definition, DocumentSymbolSite site) {
            definition = Normalize(site: definition);
            if (!definitions.Contains(item: definition)) { return; }
            if (!uses.TryGetValue(key: definition, value: out var sites)) { uses.Add(key: definition, value: (sites = [])); }
            _ = sites.Add(item: (site with { Path = Spelled(path: site.Path) }));
        }
        // One spelling per path, differing case on Windows included; a declaration is keyed by where it starts, since an
        // expanded library and its source give one declaration spans of different lengths.
        DocumentSymbolSite Normalize(DocumentSymbolSite site) => (site with { Path = Spelled(path: site.Path), Span = (site.Span with { Length = 0 }) });
        string Spelled(string path) {
            var normalized = PuckPaths.Normalize(path: path);

            if (!files.TryGetValue(key: normalized, value: out var first)) { files.Add(key: normalized, value: (first = normalized)); }
            return first;
        }
        static DocumentSymbolUses Refuse(string why) => new(Definitions: [], Refusal: why, Uses: new Dictionary<DocumentSymbolSite, IReadOnlyCollection<DocumentSymbolSite>>());
    }
}
