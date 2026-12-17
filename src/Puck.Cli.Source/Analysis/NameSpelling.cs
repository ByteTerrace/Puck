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

    private readonly Lazy<ImmutableHashSet<Document>> m_spelled = new(valueFactory: () => Holding(solution: solution, texts: texts, words: (((name.Length > AttributeSuffix.Length) && name.EndsWith(comparisonType: StringComparison.Ordinal, value: AttributeSuffix)) ? [name[..^AttributeSuffix.Length]] : [name])));
    private readonly Lazy<ImmutableHashSet<Document>> m_constructing = new(valueFactory: () => Holding(solution: solution, texts: texts, words: ["new(", "new (", "base(", "base (", "this(", "this (", "new\n", "new\r"]));

    private const string AttributeSuffix = "Attribute";

    // A name as a file writes it. An operator, an indexer, a finalizer and the compiler's own names are written another way.
    private bool IsWritten => SyntaxFacts.IsValidIdentifier(name: name);

    /// <summary>The projects whose sources can declare the name.</summary>
    public IEnumerable<Project> Declarers() => ((IsWritten && (name is not "Program"))
        ? m_spelled.Value.Select(selector: static document => document.Project.Id).Distinct().Select(selector: id => solution.GetProject(projectId: id)!)
        : solution.Projects);
    /// <summary>The documents that can use a symbol of the name.</summary>
    /// <param name="symbol">The symbol.</param>
    /// <returns>The documents, or <see langword="null"/> for any document at all.</returns>
    public IImmutableSet<Document>? UsersOf(ISymbol symbol) {
        // `using B = A;` for a whole project lets its files say B; so can a name written with an escape.
        if (!IsWritten || (symbol.Name != name) || (symbol is INamespaceSymbol) || ((symbol.Kind is not SymbolKind.NamedType) && CalledUnspelled.Contains(item: name)) || m_spelled.Value.Any(predicate: document => IsAliasedGlobally(document: document))) { return null; }
        return (symbol switch {
            // A type is constructed by a bare `new(…)`, and its constructor by `base(…)` in a file that names the type nowhere.
            INamedTypeSymbol { IsStatic: false, TypeKind: (TypeKind.Class or TypeKind.Struct or TypeKind.Enum) } or IMethodSymbol { MethodKind: MethodKind.Constructor } => m_spelled.Value.Union(other: m_constructing.Value),
            _ => m_spelled.Value,
        });
    }

    private bool IsAliasedGlobally(Document document) =>
        ((texts.TryGetValue(key: document.FilePath!, value: out var file)) && CodeText.Spells(file: file, text: "global using") && CodeText.Spells(file: file, text: "="));
    private static ImmutableHashSet<Document> Holding(Solution solution, IReadOnlyDictionary<string, CodeFile> texts, string[] words) {
        var holding = texts.Values.AsParallel().Where(predicate: file => (words.Any(predicate: word => CodeText.Spells(file: file, text: word)) || (CodeText.Spells(file: file, text: "\\u00") && words.Any(predicate: static word => SyntaxFacts.IsValidIdentifier(name: word)))))
            .Select(selector: static file => file.Path).ToList();

        return [.. holding.SelectMany(selector: path => solution.GetDocumentIdsWithFilePath(filePath: path)).Select(selector: id => solution.GetDocument(documentId: id)).OfType<Document>()];
    }
}
