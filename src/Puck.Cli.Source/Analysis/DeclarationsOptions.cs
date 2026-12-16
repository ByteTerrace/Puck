namespace Puck.Cli.Analysis;

// The parsed `puck declarations` command line. Kinds holds the AnalysisKinds --kind selected: every type kind when
// --kind was absent, plus the members --members asks for. Name, Contains and IgnoreCase match a declared simple name
// as `puck references` matches its name.
internal sealed record DeclarationsOptions {
    public required string? Attribute { get; init; }
    public required string? Base { get; init; }
    public bool Contains { get; init; }
    public required IReadOnlyList<CliGlob> Exclude { get; init; }
    public bool IgnoreCase { get; init; }
    public required IReadOnlyList<CliGlob> Include { get; init; }
    public required bool Json { get; init; }
    public required IReadOnlySet<string> Kinds { get; init; }
    public required bool Members { get; init; }
    public required string? Name { get; init; }
    public required bool Quiet { get; init; }
    public required IReadOnlyList<string> Roots { get; init; }
    // Members are emitted when asked for by --members, or implied by a member kind in --kind (asking for
    // methods and getting nothing because --members was missing would be a trap).
    public bool WantMembers =>
        (Members || Kinds.Overlaps(other: AnalysisKinds.MemberKinds));
    // A type declaration is emitted when --kind names a type kind.
    public bool WantTypes =>
        Kinds.Overlaps(other: AnalysisKinds.TypeKinds);
    // Whether a declaration's kind is one --kind selected; with --members and no member kind named, every member is.
    public bool SelectsKind(string kind) =>
        (Kinds.Contains(item: kind) || (Members && AnalysisKinds.MemberKinds.Contains(item: kind) && !Kinds.Overlaps(other: AnalysisKinds.MemberKinds)));
    // Whether a declared simple name is the one --name asks for: exactly, or holding it with --contains; ordinal, or
    // ignoring case with --ignore-case. Every name is selected when --name was absent.
    public bool Selects(string simpleName) {
        if (Name is not { } name) {
            return true;
        }

        var comparison = (IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        return (Contains ? simpleName.Contains(value: name, comparisonType: comparison) : simpleName.Equals(value: name, comparisonType: comparison));
    }
}
