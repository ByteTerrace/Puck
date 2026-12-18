namespace Puck.Cli.Analysis;

/// <summary>Which types to describe.</summary>
public sealed record AnatomyQuery {
    /// <summary>Gets the least state a type holds for a whole report to give its groups and every piece of state.</summary>
    public int Detail { get; init; }
    /// <summary>Gets whether to report every type as JSON too.</summary>
    public bool Every { get; init; }
    /// <summary>Gets the types to describe, by simple name or the end of a dotted one.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];
}
