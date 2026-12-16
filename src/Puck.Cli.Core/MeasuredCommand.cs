using System.CommandLine;
using System.Text.Json;

namespace Puck.Cli;

/// <summary>One chapter's figures as its command's report names the chapter: the unit <c>puck measure run --unit chapter</c>
/// resamples.</summary>
/// <param name="Name">The chapter's name in the report.</param>
/// <param name="Metrics">Each figure by name.</param>
public sealed record MeasurementChapter(string Name, Dictionary<string, double> Metrics);

/// <summary>A figure set (<c>puck measure request --figures</c>) a measured command reads from its own report.</summary>
/// <param name="Arguments">The arguments a command must also carry to produce the set, appended to the command as it is
/// filed; throws <see cref="ArgumentException"/>, saying why, for a command that cannot produce it.</param>
/// <param name="Read">Reads the set from one report: each figure by name, and the chapters that carry them in the report's
/// chapter order when the report has chapters.</param>
public sealed record MeasuredFigures(
    Func<ParseResult, string[]> Arguments,
    Func<ParseResult, JsonElement, (Dictionary<string, double> Figures, MeasurementChapter[]? Chapters)> Read
) {
    /// <summary>The figure set of every GPU pass's time a frame.</summary>
    public const string GpuPasses = "gpu-passes";
    /// <summary>The figure set of a cold bake: its seconds, every stage's wall, managed allocation and held bytes.</summary>
    public const string Bake = "bake";
}

/// <summary>What <c>puck measure</c> needs of a command to run it in frozen before/after pairs and read what it measured:
/// the command's own replication option, which a pair pins to one; the options whose values are World console lines, which
/// a frozen command keeps verbatim; which JSON pointers its report holds; and the figure sets it reads from that report.
/// A measured command takes <c>--world-artifact</c> and <c>--output</c>, which the pairs supply.</summary>
/// <param name="Pointer">Throws <see cref="InvalidDataException"/>, naming the pointers the command's report holds, when a
/// JSON pointer names none of them for the command as parsed.</param>
public sealed record MeasuredLane(Action<ParseResult, string> Pointer) {
    /// <summary>Gets the command's own replication option, or <see langword="null"/> for a command with none.</summary>
    public Option<int>? Replication { get; init; }
    /// <summary>Gets the options whose values are World console lines.</summary>
    public IReadOnlyList<Option> ConsoleLines { get; init; } = [];
    /// <summary>Gets the figure sets the command reads from its report, by name.</summary>
    public IReadOnlyDictionary<string, MeasuredFigures> Figures { get; init; } = new Dictionary<string, MeasuredFigures>(comparer: StringComparer.Ordinal);
}

/// <summary>A command <c>puck measure</c> can run: it declares its <see cref="MeasuredLane"/>, so the one place a lane is
/// named is the command tree, and a command filed with <c>puck measure request</c> is parsed against that tree.</summary>
/// <param name="name">The command's name.</param>
/// <param name="description">The command's description.</param>
/// <param name="lane">What <c>puck measure</c> needs of it.</param>
public sealed class MeasuredCommand(string name, string description, MeasuredLane lane) : Command(name: name, description: description) {
    /// <summary>The option a measured command reads the measured World build from.</summary>
    public const string ArtifactOption = "--world-artifact";
    /// <summary>The option a measured command writes its report under.</summary>
    public const string OutputOption = "--output";

    /// <summary>Gets what <c>puck measure</c> needs of the command.</summary>
    public MeasuredLane Lane { get; } = lane;
}
