namespace Puck.Cli.Format;

// How a pass runs. A syntactic pass rewrites one C# syntax tree at a time through the re-parsing pipeline; a semantic
// pass resolves symbols against a project compilation and runs as its own disk phase; the .puck pass parses and
// prints each .puck source.
public enum FormatPassKind {
    Syntactic,
    Semantic,
    Puck,
}
// One pass of the format pipeline, named as --only spells it.
public sealed record FormatPass(string Name, FormatPassKind Kind) {
    public bool Semantic => (Kind == FormatPassKind.Semantic);
    public bool Syntactic => (Kind == FormatPassKind.Syntactic);
}
// The single pass table. The known-name set, the --only error text, the syntactic pipeline and the bare-`format`
// set all derive from it, so there is no second list to keep in agreement. It names passes and carries no
// Roslyn type, so building the command tree (and printing its help) loads no compiler: SyntacticPasses maps a name
// to its rewriter.
public static class FormatPasses {
    // Canonical order — the order the syntactic pipeline runs in, and the order the error text lists. Every pass is
    // the house style, so a bare `format` runs them all (named-args despite its semantic cost); --only narrows a run,
    // never widens it.
    public static readonly FormatPass[] All = [
        new(
            Kind: FormatPassKind.Syntactic,
            Name: "attr-order"
        ),
        new(
            Kind: FormatPassKind.Syntactic,
            Name: "member-spacing"
        ),
        new(
            Kind: FormatPassKind.Syntactic,
            Name: "member-order"
        ),
        new(
            Kind: FormatPassKind.Semantic,
            Name: "null-pattern"
        ),
        new(
            Kind: FormatPassKind.Syntactic,
            Name: "string-merge"
        ),
        new(
            Kind: FormatPassKind.Syntactic,
            Name: "paren-clarity"
        ),
        new(
            Kind: FormatPassKind.Syntactic,
            Name: "init-order"
        ),
        new(
            Kind: FormatPassKind.Syntactic,
            Name: "trailing-comma"
        ),
        new(
            Kind: FormatPassKind.Syntactic,
            Name: "decl-spacing"
        ),
        new(
            Kind: FormatPassKind.Syntactic,
            Name: "literal-var"
        ),
        new(
            Kind: FormatPassKind.Semantic,
            Name: "named-args"
        ),
        new(
            Kind: FormatPassKind.Puck,
            Name: "puck"
        ),
    ];

    // The pass names in canonical order, for help and the unknown-pass error.
    public static string Names =>
        string.Join(
            separator: ", ",
            values: All.Select(selector: static pass => pass.Name)
        );

    // The names a bare `format` selects: every pass.
    public static HashSet<string> DefaultSelection() =>
        All.Select(selector: static pass => pass.Name).ToHashSet(comparer: StringComparer.Ordinal);
    public static bool IsKnown(string name) =>
        All.Any(predicate: pass => string.Equals(
            a: pass.Name,
            b: name,
            comparisonType: StringComparison.Ordinal
        ));
}
