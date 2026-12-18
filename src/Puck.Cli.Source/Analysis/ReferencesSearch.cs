using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;

namespace Puck.Cli.Analysis;

/// <summary>
/// The semantic search behind <c>puck references</c>. It asks the compiler which symbol each name means, so it sees
/// through extension methods, <c>using</c> aliases, overload resolution and generic instantiation, the four places where
/// text matching gives a wrong answer. In exchange it is blind to any file the project system does not compile.
/// <para>
/// Its records depend on the state searched and nothing else: symbols no name tells apart (one source file compiled into
/// several assemblies) are reported as one, and every list is put in a total order.
/// </para>
/// </summary>
internal static class ReferencesSearch {
    /// <summary>Searches a solution.</summary>
    /// <param name="solution">The projects to search.</param>
    /// <param name="texts">The files the solution's documents hold, by full path.</param>
    /// <param name="query">What to find.</param>
    /// <param name="relativeTo">The directory paths are shown relative to.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <returns>The records: each matched declaration's own lines, then what the query asks about it.</returns>
    public static async Task<IReadOnlyList<AnalysisRecord>> FindAsync(Solution solution, IReadOnlyDictionary<string, CodeFile> texts, ReferencesQuery query, string relativeTo, CancellationToken cancellationToken) {
        var records = new List<AnalysisRecord>();
        var seen = new HashSet<(string, int, int, string)>();
        var spelling = new NameSpelling(name: query.Name, solution: solution, texts: texts);
        var found = await FindTargetsAsync(cancellationToken: cancellationToken, query: query, solution: solution, spelling: spelling).ConfigureAwait(continueOnCapturedContext: false);

        // Declarations ordered by display string then documentation-comment id, so groups are stable across runs.
        foreach (var same in found.GroupBy(keySelector: static symbol => (Display: symbol.ToDisplayString(), Identity: Identity(symbol: symbol)))
            .OrderBy(comparer: StringComparer.Ordinal, keySelector: static same => same.Key.Display).ThenBy(comparer: StringComparer.Ordinal, keySelector: static same => same.Key.Identity)) {
            Emit(hits: same.Select(selector: static symbol => (symbol, Locations: ((IEnumerable<Location>)symbol.Locations))), relation: "decl", source: false);
            if (query.Relation == ReferencesRelation.Decl) { continue; }
            if (query.Relation == ReferencesRelation.Ref) {
                foreach (var (_, hits) in await ReferencesToAsync(symbols: [.. same]).ConfigureAwait(continueOnCapturedContext: false)) { Emit(hits: hits, relation: "ref", source: true); }
            } else {
                var related = await Task.WhenAll(tasks: same.Select(selector: symbol => RelatedAsync(cancellationToken: cancellationToken, relation: query.Relation, solution: solution, symbol: symbol))).ConfigureAwait(continueOnCapturedContext: false);

                foreach (var group in related.SelectMany(selector: static symbols => symbols).Distinct(comparer: SymbolEqualityComparer.Default).OfType<ISymbol>()
                    .GroupBy(keySelector: static symbol => (Display: symbol.ToDisplayString(), Identity: Identity(symbol: symbol)))
                    .OrderBy(comparer: StringComparer.Ordinal, keySelector: static group => group.Key.Display).ThenBy(comparer: StringComparer.Ordinal, keySelector: static group => group.Key.Identity)) {
                    Emit(hits: group.Select(selector: static symbol => (symbol, Locations: ((IEnumerable<Location>)symbol.Locations))), relation: query.Relation.ToString().ToLowerInvariant(), source: false);
                }
            }
        }
        return records;

        // The references to symbols no name tells apart, by the definition each resolves to.
        async Task<IReadOnlyList<((string, string) Key, List<(ISymbol, IEnumerable<Location>)> Hits)>> ReferencesToAsync(IReadOnlyList<ISymbol> symbols) {
            // A plain list: a concurrent bag's contents outlive it until finalizers run, and a symbol holds its whole compilation.
            var groups = new List<(ISymbol Definition, IReadOnlyList<Location> Locations)>();

            await Parallel.ForEachAsync(body: async (symbol, token) => {
                var documents = await spelling.UsersOfAsync(cancellationToken: token, symbol: symbol).ConfigureAwait(continueOnCapturedContext: false);

                foreach (var group in await SymbolFinder.FindReferencesAsync(cancellationToken: token, documents: documents, solution: solution, symbol: symbol).ConfigureAwait(continueOnCapturedContext: false)) {
                    // The search cascades: constructing a type reports under the constructor's group, and an interface-dispatched
                    // call reports under the interface's. --strict keeps only the queried symbol's own group and hides both.
                    if (query.Strict && !SymbolEqualityComparer.Default.Equals(x: group.Definition, y: symbol)) { continue; }
                    IReadOnlyList<Location> locations = [.. group.Locations.Select(selector: static location => location.Location).Where(predicate: location => (!query.NoDoc || !IsInDocumentation(location: location)))];

                    lock (groups) { groups.Add(item: (group.Definition, locations)); }
                }
            }, parallelOptions: new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 4 }, source: symbols).ConfigureAwait(continueOnCapturedContext: false);
            return [.. groups.GroupBy(keySelector: static group => (Display: group.Definition.ToDisplayString(), Identity: Identity(symbol: group.Definition)))
                .OrderBy(comparer: StringComparer.Ordinal, keySelector: static group => group.Key.Display).ThenBy(comparer: StringComparer.Ordinal, keySelector: static group => group.Key.Identity)
                .Select(selector: static group => ((((string, string))group.Key), group.Select(selector: static hit => (hit.Definition, ((IEnumerable<Location>)hit.Locations))).ToList()))];
        }
        // Adds one record for each place, in position order. A symbol from a referenced assembly has no place in the
        // source; it is still a declaration, reported at line 0 of its assembly so the record shape stays uniform.
        void Emit(IEnumerable<(ISymbol Symbol, IEnumerable<Location> Locations)> hits, string relation, bool source) {
            var places = new SortedSet<(string Path, int Line, int Column)>(comparer: Comparer<(string Path, int Line, int Column)>.Create(comparison: static (left, right) =>
                ((string.CompareOrdinal(strA: left.Path, strB: right.Path) is var path and not 0) ? path : (left.Line, left.Column).CompareTo(other: (right.Line, right.Column)))));
            ISymbol? first = null;

            foreach (var (symbol, locations) in hits) {
                var placed = false;

                first ??= symbol;
                foreach (var location in locations.Where(predicate: static location => location.IsInSource)) {
                    var start = location.GetLineSpan().StartLinePosition;

                    placed = true;
                    _ = places.Add(item: (PathOf(location: location, relativeTo: relativeTo), (start.Line + 1), (start.Character + 1)));
                }
                if (!placed && !source) { _ = places.Add(item: ((symbol.ContainingAssembly?.Name ?? "metadata"), 0, 0)); }
            }
            if (first is null) { return; }
            var identity = Identity(symbol: first);
            var kind = KindOf(symbol: first);
            var name = first.ToDisplayString();

            foreach (var (path, line, column) in places) {
                if (seen.Add(item: (path, line, column, identity))) { records.Add(item: new AnalysisRecord(Column: column, Detail: null, Kind: kind, Line: line, Name: name, Path: path, Relation: relation)); }
            }
        }
    }

    // Matching asks each compilation for the symbols its sources declare. --kind only narrows results after the fact: the
    // search always runs at the widest filter first, since a kind filter also changes which symbol sets get enumerated.
    private static async Task<IReadOnlyCollection<ISymbol>> FindTargetsAsync(Solution solution, NameSpelling spelling, ReferencesQuery query, CancellationToken cancellationToken) {
        var found = new List<ISymbol>();
        // A top-level-statements file declares no type, so the compiler synthesizes `Program`/`<Main>$` with real source
        // locations that the declaration index does not carry. Asking each compilation for its entry point is exact.
        var entries = (query.Selects(candidate: "Program") || query.Selects(candidate: "<Main>$"));

        await Parallel.ForEachAsync(body: async (project, token) => {
            if (await project.GetCompilationAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false) is not { } compilation) { return; }
            // Searching referenced assemblies too is opt-in: a metadata match then drives a full-solution reference search
            // that can only come back empty.
            foreach (var symbol in (query.Metadata
                ? await SymbolFinder.FindDeclarationsAsync(cancellationToken: token, filter: SymbolFilter.All, ignoreCase: query.IgnoreCase, name: query.Name, project: project).ConfigureAwait(continueOnCapturedContext: false)
                : compilation.GetSymbolsWithName(cancellationToken: token, filter: SymbolFilter.All, predicate: query.Selects))) { lock (found) { found.Add(item: symbol); } }
            if (entries && (compilation.GetEntryPoint(cancellationToken: token) is { } entry)) {
                foreach (var symbol in ((ISymbol[])[entry, entry.ContainingType])) {
                    if (symbol.Locations.Any(predicate: static location => location.IsInSource) && query.Selects(candidate: symbol.Name)) { lock (found) { found.Add(item: symbol); } }
                }
            }
        }, parallelOptions: new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(val1: 2, val2: (Environment.ProcessorCount / 2)) }, source: ((query.Contains || query.IgnoreCase || query.Metadata) ? solution.Projects : spelling.Declarers())).ConfigureAwait(continueOnCapturedContext: false);

        return [.. found.Distinct(comparer: SymbolEqualityComparer.Default).OfType<ISymbol>()
            .Where(predicate: symbol => query.Kinds.Contains(item: KindOf(symbol: symbol)))
            .Where(predicate: symbol => ((query.Containing is null) || symbol.ToDisplayString().Contains(comparisonType: StringComparison.Ordinal, value: query.Containing)))];
    }
    private static async Task<IEnumerable<ISymbol>> RelatedAsync(ISymbol symbol, Solution solution, ReferencesRelation relation, CancellationToken cancellationToken) => relation switch {
        ReferencesRelation.Impl => await SymbolFinder.FindImplementationsAsync(cancellationToken: cancellationToken, solution: solution, symbol: symbol).ConfigureAwait(continueOnCapturedContext: false),
        ReferencesRelation.Override => await SymbolFinder.FindOverridesAsync(cancellationToken: cancellationToken, solution: solution, symbol: symbol).ConfigureAwait(continueOnCapturedContext: false),
        _ => (symbol switch {
            INamedTypeSymbol { TypeKind: TypeKind.Interface } type => await SymbolFinder.FindDerivedInterfacesAsync(cancellationToken: cancellationToken, solution: solution, transitive: true, type: type).ConfigureAwait(continueOnCapturedContext: false),
            INamedTypeSymbol type => await SymbolFinder.FindDerivedClassesAsync(cancellationToken: cancellationToken, solution: solution, transitive: true, type: type).ConfigureAwait(continueOnCapturedContext: false),
            _ => [],
        }),
    };
    // A stable identity key for a definition, used to tell two same-position records apart.
    private static string Identity(ISymbol symbol) =>
        (symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString());
    // A symbol's kind in the analysis verbs' one vocabulary (AnalysisKinds): what its records print and what --kind
    // holds it to, decided on the found symbol rather than inside the search.
    private static string KindOf(ISymbol symbol) => symbol switch {
        INamespaceSymbol => AnalysisKinds.Namespace,
        INamedTypeSymbol { IsRecord: true } => "record",
        INamedTypeSymbol { TypeKind: TypeKind.Struct } => "struct",
        INamedTypeSymbol { TypeKind: TypeKind.Interface } => "interface",
        INamedTypeSymbol { TypeKind: TypeKind.Enum } => "enum",
        INamedTypeSymbol { TypeKind: TypeKind.Delegate } => "delegate",
        ITypeSymbol => "class",
        IMethodSymbol { MethodKind: (MethodKind.Constructor or MethodKind.StaticConstructor) } => "ctor",
        IPropertySymbol => "property",
        IFieldSymbol => "field",
        IEventSymbol => "event",
        _ => "method",
    };
    // Whether a reference location sits inside XML documentation. `<see cref="..."/>` targets come back
    // as ordinary reference locations — neither implicit nor candidate — so a symbol whose only inbound
    // references are documentation crefs is not actually used by any code.
    private static bool IsInDocumentation(Location location) =>
        ((location.SourceTree is { } tree) && (tree.GetRoot().FindToken(findInsideTrivia: true, position: location.SourceSpan.Start).Parent?.FirstAncestorOrSelf<DocumentationCommentTriviaSyntax>() is not null));
    private static string PathOf(Location location, string relativeTo) => CliPaths.ToDisplay(fullPath: location.GetLineSpan().Path, relativeTo: relativeTo);
}
