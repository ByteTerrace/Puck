namespace Puck.Cli.Analysis;

/// <summary>Which declarations of which files to list. Name, Contains and IgnoreCase match a declared simple name as
/// <see cref="ReferencesQuery"/> matches its name.</summary>
public sealed record DeclarationsQuery {
    /// <summary>Gets the full paths of the files to read.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];
    /// <summary>Gets a fragment some attribute's name must hold, or <see langword="null"/>.</summary>
    public string? Attribute { get; init; }
    /// <summary>Gets a fragment the base list must hold, or <see langword="null"/>.</summary>
    public string? Base { get; init; }
    /// <summary>Gets whether <see cref="Name"/> is a fragment.</summary>
    public bool Contains { get; init; }
    /// <summary>Gets whether <see cref="Name"/> matches in any case.</summary>
    public bool IgnoreCase { get; init; }
    /// <summary>Gets whether the answer's lines are JSON.</summary>
    public bool Json { get; init; }
    /// <summary>Gets the kinds to list: every type kind when none was asked for.</summary>
    public required IReadOnlySet<string> Kinds { get; init; }
    /// <summary>Gets whether to list members too.</summary>
    public bool Members { get; init; }
    /// <summary>Gets the simple name to match, or <see langword="null"/> for every one.</summary>
    public string? Name { get; init; }

    // A kind --kind selected; with --members and no member kind named, every member kind is. Asking for a member kind
    // lists members whether or not --members was passed.
    private bool SelectsKind(string kind) =>
        (Kinds.Contains(item: kind) || (Members && AnalysisKinds.MemberKinds.Contains(item: kind) && !Kinds.Overlaps(other: AnalysisKinds.MemberKinds)));

    /// <summary>Whether a declaration is one the query asks for.</summary>
    internal bool Selects(Declaration declaration) => (
        SelectsKind(kind: declaration.Kind) &&
        ((Name is not { } name) || AnalysisKinds.Matches(candidate: declaration.SimpleName, contains: Contains, ignoreCase: IgnoreCase, name: name)) &&
        ((Base is not { } bases) || (declaration.Bases?.Contains(comparisonType: StringComparison.Ordinal, value: bases) is true)) &&
        ((Attribute is not { } attribute) || declaration.Attributes.Any(predicate: candidate => candidate.Contains(comparisonType: StringComparison.Ordinal, value: attribute)))
    );

    /// <summary>Whether a file could declare something the query asks for, judged by its text alone: what is matched is
    /// spelled in the file, except where case is ignored.</summary>
    public bool MaySelectFrom(CodeFile file) => (
        CodeText.HasEscapes(file: file) || (((Name is not { } name) || IgnoreCase || CodeText.Spells(file: file, text: Word(text: name))) &&
        ((Base is not { } bases) || CodeText.Spells(file: file, text: Word(text: bases))) &&
        ((Attribute is not { } attribute) || CodeText.Spells(file: file, text: Word(text: attribute))))
    );

    // The longest run of the fragment that a file spells as it stands: spaces and comments may part the rest.
    private static string Word(string text) {
        var longest = string.Empty;

        for (var start = 0; (start < text.Length); start++) {
            var end = start;

            while ((end < text.Length) && (char.IsLetterOrDigit(c: text[end]) || (text[end] == '_'))) { end++; }
            if ((end - start) > longest.Length) { longest = text[start..end]; }
            if (end > start) { start = end; }
        }
        return longest;
    }
}
