namespace Puck.Cli.Canary;

public enum CanaryBootShape {
    Headless,
    Windowed,
    /// <summary>A multi-boot leg through <c>Puck.Launcher.Stub</c> rather than <c>Puck.World.dll</c> directly — the
    /// only shape that observes a second process launch.</summary>
    Stub,
}
public enum CanaryCommandOutcome {
    Accepted,
    Refused,
}
public enum CanaryStream {
    Stdout,
    Stderr,
}
public enum CanaryLineMatch {
    Exact,
    Contains,
}
public enum CanaryRelationOperator {
    Equal,
    NotEqual,
    Greater,
    BetweenInclusive,
    AtLeast,
    AtMost,
    MinimumMargin,
}
public sealed record CanaryManifest(
    string Binding,
    CanaryBootShape BootShape,
    CanaryLeg Discriminating,
    string DirectoryPath,
    IReadOnlyList<string> Fixtures,
    string Id,
    CanaryLeg Positive,
    IReadOnlyList<string> Requirements,
    // The wall-clock ceiling one boot of a leg may take before the runner kills it. Not the leg's length: every leg
    // ends when its script ends, because the runner closes the script with wire.errors and quit.
    int TimeoutSeconds,
    string Title,
    // Whether every leg runs alone on the machine, with no other leg beside it: the manifest's own declaration that
    // its observation depends on how busy the machine is (for instance several processes whose independent wall
    // clocks must line up), never a property derived from its boot shape or requirements.
    bool Exclusive = false
) {
    /// <summary>Whether every leg holds one of the run's GPU slots: it boots a windowed World, or declares the
    /// <c>gpu</c> requirement.</summary>
    public bool UsesGpu => ((BootShape == CanaryBootShape.Windowed) || Requirements.Contains(
        comparer: StringComparer.Ordinal,
        value: "gpu"
    ));
}
public sealed record CanaryLeg(
    IReadOnlyList<CanaryAssertion> Assertions,
    IReadOnlyList<CanaryCommandClaim> Commands,
    string Name,
    string ScriptPath,
    string WorldPath,
    // The declared world a composition source boots in place of its entry (World's --entry), or null.
    string? Entry = null,
    // A second boot of the leg after its first process exits, or null.
    CanaryRelaunch? Relaunch = null,
    // Opts this leg into the world document's existing command schedule. Its exports remain under
    // the run directory, beside capture evidence; absent leaves ordinary boots unchanged.
    bool RunSchedule = false
);
// A second boot uses a saved document from the leg's run directory, a repository fixture, or the leg's own world when
// neither is named. It shares the state directory and runs its own script. Assertions read both boots' streams in order;
// each boot's commands are accounted against its own process.
public sealed record CanaryRelaunch(IReadOnlyList<CanaryCommandClaim> Commands, string ScriptPath, string? WorldFileName, string? WorldSourcePath = null);
public sealed record CanaryCommandClaim(string Verb, int Occurrence, CanaryCommandOutcome Outcome, CanaryStream? StreamOverride);
public abstract record CanaryAssertion(string Name);

internal sealed record CanaryLineAssertion(
    CanaryLineMatch Match,
    string Name,
    bool Present,
    CanaryStream Stream,
    string Text
) : CanaryAssertion(Name: Name);

public sealed record CanaryResponseAssertion(
    int Count,
    IReadOnlyList<CanaryValueExtraction> Extractions,
    string Name,
    int Occurrence,
    CanaryStream Stream,
    string Verb
) : CanaryAssertion(Name: Name);
// Lines that must each appear, in the listed order: every line matches at an index past the previous line's match.
public sealed record CanaryLineOrderAssertion(
    IReadOnlyList<string> Lines,
    CanaryLineMatch Match,
    string Name,
    CanaryStream Stream
) : CanaryAssertion(Name: Name);

internal sealed record CanarySequenceAssertion(
    string Name,
    IReadOnlyList<CanaryResponseSelector> Responses,
    CanaryStream Stream
) : CanaryAssertion(Name: Name);

public sealed record CanaryRelationAssertion(
    CanaryOperand Left,
    double? Margin,
    double? Maximum,
    double? Minimum,
    string Name,
    CanaryRelationOperator Operator,
    CanaryOperand? Right
) : CanaryAssertion(Name: Name);

internal sealed record CanaryFileDifferenceAssertion(
    string After,
    string Before,
    bool Different,
    string Name
) : CanaryAssertion(Name: Name);
internal sealed record CanaryResponseSelector(string Verb, int Occurrence, int Count);

// Line, when set, reads the field from the first continuation line of the selected response that starts with it
// (after the transcript's indent) instead of from the response's own first line. After, when set, starts that search
// past the first continuation line that starts with it, so one of several lines alike is read by the line heading it.
// A Line naming a whole counter kind reads that "<kind> <value>" line's value under the kind as the Field.
public sealed record CanaryValueExtraction(string Field, int? Component, string Name, string? Line = null, string? After = null);
// Minus, when set, names a second extracted value subtracted from ValueName's: the operand is then the numeric
// difference, so a relation can hold the change between two reads of one counter against another's.
public sealed record CanaryOperand(string? ValueName, string? StringLiteral, double? NumberLiteral, string? Minus = null);
