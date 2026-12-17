namespace Puck.Cli.Analysis;

/// <summary>What to report about each declaration a name matches. Its word is the relation column each record prints.</summary>
public enum ReferencesRelation {
    /// <summary>Every reference to the declaration (the default).</summary>
    Ref,
    /// <summary>The declaration itself and nothing else.</summary>
    Decl,
    /// <summary>Implementations of an interface or of an interface member.</summary>
    Impl,
    /// <summary>Overrides of a virtual or abstract member.</summary>
    Override,
    /// <summary>Derived types.</summary>
    Derived,
}

/// <summary>Which symbols to find, by name, and what to report about each.</summary>
public sealed record ReferencesQuery {
    /// <summary>Gets a fragment the symbol's display string must hold, or <see langword="null"/>.</summary>
    public string? Containing { get; init; }
    /// <summary>Gets whether <see cref="Name"/> is a fragment.</summary>
    public bool Contains { get; init; }
    /// <summary>Gets whether <see cref="Name"/> matches in any case.</summary>
    public bool IgnoreCase { get; init; }
    /// <summary>Gets whether the answer's lines are JSON.</summary>
    public bool Json { get; init; }
    /// <summary>Gets the kinds to match.</summary>
    public required IReadOnlySet<string> Kinds { get; init; }
    /// <summary>Gets whether symbols of referenced assemblies match too.</summary>
    public bool Metadata { get; init; }
    /// <summary>Gets the simple name to match.</summary>
    public required string Name { get; init; }
    /// <summary>Gets whether to leave out references in documentation.</summary>
    public bool NoDoc { get; init; }
    /// <summary>Gets what to report.</summary>
    public ReferencesRelation Relation { get; init; }
    /// <summary>Gets whether to keep only references to the matched symbol itself.</summary>
    public bool Strict { get; init; }

    /// <summary>Whether a symbol's simple name is the one asked for.</summary>
    public bool Selects(string candidate) => AnalysisKinds.Matches(candidate: candidate, contains: Contains, ignoreCase: IgnoreCase, name: Name);
}
