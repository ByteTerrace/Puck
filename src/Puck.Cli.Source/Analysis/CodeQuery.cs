using System.Text.Json.Serialization;

namespace Puck.Cli.Analysis;

/// <summary>One question about the checkout's C# code, whole enough for another process to answer.</summary>
/// <param name="Solution">The full path of the solution, or of the project for a target outside one, whose projects are
/// read.</param>
/// <param name="Configuration">The configuration they are read under.</param>
/// <param name="Base">The directory the answer shows paths relative to.</param>
/// <param name="AllowPartial">Whether a state with gaps may be answered for.</param>
public sealed record CodeQuery(string Solution, string Configuration, string Base, bool AllowPartial) {
    /// <summary>Gets the project the answer is confined to, with the projects it references; <see langword="null"/> for all.</summary>
    public string? Project { get; init; }
    /// <summary>Gets the question, when it asks for references.</summary>
    public ReferencesQuery? References { get; init; }
    /// <summary>Gets the question, when it asks what types hold.</summary>
    public AnatomyQuery? Anatomy { get; init; }
    /// <summary>Gets the question, when it asks for declarations read off syntax, which needs no project.</summary>
    public DeclarationsQuery? Declarations { get; init; }

    /// <summary>Gets the verb that asks it.</summary>
    [JsonIgnore]
    public string Verb => ((References is not null) ? "references" : ((Anatomy is not null) ? "anatomy" : "declarations"));
}

/// <summary>The answer to one <see cref="CodeQuery"/>.</summary>
/// <param name="ExitCode">The verdict, as the verb exits: found, not found, or refused.</param>
/// <param name="Output">The lines of the answer.</param>
/// <param name="Messages">What to tell the reader beside it: why it was refused, what was not found, what to run instead.</param>
/// <param name="Coverage">What it describes, or <see langword="null"/> for a refusal made before a state was read.</param>
public sealed record CodeAnswer(int ExitCode, IReadOnlyList<string> Output, IReadOnlyList<string> Messages, CodeCoverage? Coverage) {
    /// <summary>Gets the lines of the file the question asked to have written, or <see langword="null"/>.</summary>
    public IReadOnlyList<string>? Document { get; init; }

    /// <summary>Refuses a question.</summary>
    /// <param name="message">Why, and what to do instead.</param>
    /// <returns>The refusal.</returns>
    public static CodeAnswer Refuse(string message) => new(Coverage: null, ExitCode: CliExit.Refused, Messages: [message], Output: []);

    /// <summary>Writes the answer the way a verb does: its lines on standard output, everything else on standard error.</summary>
    /// <param name="verb">The verb that asked.</param>
    /// <param name="quiet">Whether to leave everything but a refusal to the exit code.</param>
    /// <returns>The exit code.</returns>
    public int Write(string verb, bool quiet) {
        if (!quiet) {
            foreach (var line in Output) { Console.Out.WriteLine(value: line); }
        }
        if (quiet && (ExitCode != CliExit.Refused)) { return ExitCode; }
        foreach (var notice in (Coverage?.Notices ?? [])) { Console.Error.WriteLine(value: $"{verb}: {notice}"); }
        foreach (var message in Messages) { Console.Error.WriteLine(value: $"{verb}: {message}"); }
        if (Coverage is { } coverage) {
            foreach (var gap in coverage.Gaps.Take(count: 10)) { Console.Error.WriteLine(value: $"{verb}: missing: {gap}"); }
            if (coverage.Gaps.Count > 10) { Console.Error.WriteLine(value: $"{verb}: missing: {(coverage.Gaps.Count - 10)} more"); }
            Console.Error.WriteLine(value: $"{verb}: {coverage.Describe()}.");
        }
        return ExitCode;
    }
}
