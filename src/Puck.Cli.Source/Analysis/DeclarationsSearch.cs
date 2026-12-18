using Microsoft.CodeAnalysis.CSharp;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>The syntax search behind <c>puck declarations</c>. What a file declares is read once for its bytes.</summary>
internal static class DeclarationsSearch {
    private static readonly CodeDerivedTable<CodeFile, IReadOnlyList<Declaration>> Read = new();

    /// <summary>What a file declares.</summary>
    public static IReadOnlyList<Declaration> Of(CodeFile file) =>
        Read.GetValue(derive: static file => DeclarationsWalker.Read(root: CSharpSyntaxTree.ParseText(text: CodeText.Of(file: file)).GetRoot()), key: file);
    /// <summary>Lists the declarations a query selects.</summary>
    /// <param name="files">The files, as one state of the tree holds them.</param>
    /// <param name="query">The query.</param>
    /// <param name="relativeTo">The directory paths are shown relative to.</param>
    /// <returns>The records, in path then position order.</returns>
    public static IReadOnlyList<AnalysisRecord> Find(IEnumerable<CodeFile> files, DeclarationsQuery query, string relativeTo) => DeclarationsWalker.Collect(
        files: [.. files.AsParallel().Where(predicate: query.MaySelectFrom)],
        query: query,
        read: file => (CliPaths.ToDisplay(fullPath: file.Path, relativeTo: relativeTo), Of(file: file))
    );
}
