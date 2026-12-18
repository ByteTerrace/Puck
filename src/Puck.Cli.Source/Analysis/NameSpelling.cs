using System.Collections.Concurrent;
using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Puck.Cli.Analysis;

/// <summary>
/// Where a name can be declared or used, judged by text before anything is compiled, so that a question compiles only the
/// projects it is about. It may name a file too many and never one too few: whatever the language lets a file use without
/// spelling the name keeps every file that could.
/// </summary>
/// <param name="solution">The projects.</param>
/// <param name="texts">The files their documents hold, by full path.</param>
/// <param name="name">The name.</param>
internal sealed class NameSpelling(Solution solution, IReadOnlyDictionary<string, CodeFile> texts, string name) {
    // Members the language calls without naming them: loops, awaits, disposal, deconstruction, collection initializers,
    // ranges, patterns, queries and interpolated strings.
    private static readonly HashSet<string> CalledUnspelled = new(collection: [
        "Add", "AddRange", "Aggregate", "AppendFormatted", "AppendLiteral", "AsSpan", "AsTask", "AwaitOnCompleted", "AwaitUnsafeOnCompleted", "Cast", "Compose", "Concat", "Count", "Create", "Current", "Deconstruct", "Dispose",
        "DisposeAsync", "Equals", "GetAsyncEnumerator", "GetAwaiter", "GetEnumerator", "GetHashCode", "GetPinnableReference", "GetResult", "GetSubArray", "GroupBy", "GroupJoin", "Invoke", "IsCompleted", "Item", "Join", "Length", "MoveNext",
        "MoveNextAsync", "OnCompleted", "OrderBy", "OrderByDescending", "PrintMembers", "Select", "SelectMany", "SetException", "SetResult", "SetStateMachine", "Slice", "Start", "Task", "ThenBy", "ThenByDescending", "ToString",
        "UnsafeOnCompleted", "Where",
    ], comparer: StringComparer.Ordinal);

    private readonly Lazy<HashSet<ProjectId>> m_allProjects = new(valueFactory: () => [.. solution.Projects.Select(selector: static project => project.Id)]);
    private readonly Lazy<ImmutableHashSet<Document>> m_spelled = new(valueFactory: () => Holding(solution: solution, texts: texts, words: (((name.Length > AttributeSuffix.Length) && name.EndsWith(comparisonType: StringComparison.Ordinal, value: AttributeSuffix)) ? [name[..^AttributeSuffix.Length]] : [name])));
    private readonly ConcurrentDictionary<(INamedTypeSymbol Type, bool StaticOnly), Lazy<Task<TypeReach>>> m_reaches = new(comparer: ReachKeyComparer.Instance);

    private const string AttributeSuffix = "Attribute";

    // A name as a file writes it. An operator, an indexer, a finalizer and the compiler's own names are written another way.
    private bool IsWritten => SyntaxFacts.IsValidIdentifier(name: name);

    /// <summary>The projects whose sources can declare the name.</summary>
    public IEnumerable<Project> Declarers() => ((IsWritten && (name is not "Program"))
        ? m_spelled.Value.Select(selector: static document => document.Project.Id).Distinct().Select(selector: id => solution.GetProject(projectId: id)!)
        : solution.Projects);
    /// <summary>The documents that can use a symbol of the name.</summary>
    /// <param name="symbol">The symbol.</param>
    /// <param name="cancellationToken">Cancels reachability inspection.</param>
    /// <returns>The documents, or <see langword="null"/> for any document at all.</returns>
    public async Task<IImmutableSet<Document>?> UsersOfAsync(ISymbol symbol, CancellationToken cancellationToken) {
        if (!IsWritten || (symbol.Name != name) || (symbol is INamespaceSymbol) || ((symbol.Kind is not SymbolKind.NamedType) && CalledUnspelled.Contains(item: name))) { return null; }
        var dependent = DependentProjectsOf(symbol: symbol);
        var spelled = ((dependent is null)
            ? m_spelled.Value
            : [.. m_spelled.Value.Where(predicate: document => dependent.Contains(item: document.Project.Id))]);

        // `using B = A;` for a whole project lets its files say B; so can a name written with an escape.
        if (symbol is not (INamedTypeSymbol or IMethodSymbol { MethodKind: MethodKind.Constructor })) {
            return (spelled.Any(predicate: IsAliasedGlobally) ? null : spelled);
        }
        var targetType = ((symbol as INamedTypeSymbol) ?? symbol.ContainingType);
        var hasGlobalAlias = spelled.Any(predicate: IsAliasedGlobally);
        var staticOrNoCtor = (targetType.IsStatic ||
            (targetType.TypeKind is TypeKind.Interface or TypeKind.Delegate) ||
            ((targetType.TypeKind == TypeKind.Class) && targetType.Constructors.All(predicate: static ctor => (ctor.DeclaredAccessibility == Accessibility.Private))));

        if (staticOrNoCtor && !hasGlobalAlias) { return spelled; }
        var projects = (dependent ?? m_allProjects.Value);
        var reach = await ReachOfAsync(cancellationToken: cancellationToken, projects: projects, staticOnly: staticOrNoCtor, targetType: targetType).ConfigureAwait(continueOnCapturedContext: false);

        if (reach.FellBack) { return null; }
        var allowBase = (!staticOrNoCtor && (targetType.TypeKind == TypeKind.Class) && !targetType.IsSealed);
        var extra = ImmutableHashSet.CreateBuilder<Document>();

        extra.UnionWith(other: spelled);
        foreach (var projectId in projects) {
            if (solution.GetProject(projectId: projectId) is not { Language: LanguageNames.CSharp } project) { continue; }
            foreach (var document in project.Documents) {
                if ((document.FilePath is not { } path) || !texts.TryGetValue(key: path, value: out var file)) { continue; }
                if (reach.MayReach(
                    file: file,
                    projectId: projectId,
                    usesCarrier: f => (!staticOrNoCtor && (CodeText.Spells(file: f, text: "new") || (allowBase && CodeText.Spells(file: f, text: "base"))))
                )) {
                    _ = extra.Add(item: document);
                }
            }
        }
        return extra.ToImmutable();
    }

    private Task<TypeReach> ReachOfAsync(INamedTypeSymbol targetType, bool staticOnly, HashSet<ProjectId> projects, CancellationToken cancellationToken) =>
        m_reaches.GetOrAdd(
            key: (targetType.OriginalDefinition, staticOnly),
            valueFactory: key => new Lazy<Task<TypeReach>>(valueFactory: () => TypeReach.ComputeAsync(
                cancellationToken: cancellationToken,
                projects: projects,
                seedTypeNames: [key.Type.Name],
                solution: solution,
                staticOnly: key.StaticOnly,
                texts: texts
            ))
        ).Value;
    private HashSet<ProjectId>? DependentProjectsOf(ISymbol symbol) {
        if (symbol.ContainingAssembly is not { } assembly) { return null; }
        var defining = new List<ProjectId>();

        if (solution.GetProject(assemblySymbol: assembly) is { } own) { defining.Add(item: own.Id); }
        foreach (var project in solution.Projects) {
            if (string.Equals(a: project.AssemblyName, b: assembly.Name, comparisonType: StringComparison.Ordinal) && !defining.Contains(item: project.Id)) {
                defining.Add(item: project.Id);
            }
        }
        if (defining.Count == 0) { return null; }
        var graph = solution.GetProjectDependencyGraph();
        var projects = new HashSet<ProjectId>(collection: defining);

        foreach (var id in defining) {
            projects.UnionWith(other: graph.GetProjectsThatTransitivelyDependOnThisProject(projectId: id));
        }
        return projects;
    }
    private bool IsAliasedGlobally(Document document) =>
        ((texts.TryGetValue(key: document.FilePath!, value: out var file)) && CodeText.Spells(file: file, text: "global using") && CodeText.Spells(file: file, text: "="));
    private static ImmutableHashSet<Document> Holding(Solution solution, IReadOnlyDictionary<string, CodeFile> texts, string[] words) {
        var holding = texts.Values.AsParallel().Where(predicate: file => words.Any(predicate: word => CodeText.Spells(file: file, text: word)))
            .Select(selector: static file => file.Path).ToList();

        return [.. holding.SelectMany(selector: path => solution.GetDocumentIdsWithFilePath(filePath: path)).Select(selector: id => solution.GetDocument(documentId: id)).OfType<Document>()];
    }

    private sealed class ReachKeyComparer : IEqualityComparer<(INamedTypeSymbol Type, bool StaticOnly)> {
        public static readonly ReachKeyComparer Instance = new();

        public bool Equals((INamedTypeSymbol Type, bool StaticOnly) x, (INamedTypeSymbol Type, bool StaticOnly) y) =>
            ((x.StaticOnly == y.StaticOnly) && SymbolEqualityComparer.Default.Equals(x: x.Type, y: y.Type));
        public int GetHashCode((INamedTypeSymbol Type, bool StaticOnly) obj) =>
            HashCode.Combine(value1: SymbolEqualityComparer.Default.GetHashCode(obj: obj.Type), value2: obj.StaticOnly);
    }
}
