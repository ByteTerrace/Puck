using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Puck.Abstractions;

/// <summary>Names the steps of a routine that ran long on a thread that holds the frame. The routine takes a
/// <see cref="Stopwatch"/> timestamp before its first step and after each; a run of 10 ms or more writes one line to its
/// source's diagnostics (<see cref="EngineDiagnostics.For"/>) with each step's milliseconds, and a shorter run pays only
/// the timestamps.</summary>
public static class LongSteps {
    private static readonly long LongTicks = (Stopwatch.Frequency / 100L);

    /// <summary>Writes the line when the marks span 10 ms or more.</summary>
    /// <param name="marks">The timestamps: one before the first step and one after each step.</param>
    /// <param name="steps">The steps' names, one fewer than <paramref name="marks"/>.</param>
    /// <param name="source">The diagnostic source the line is written to, such as <c>Puck.SdfVm</c>.</param>
    /// <param name="tag">The line's opening words, naming the routine.</param>
    /// <param name="countName">The name of how much the routine had to do, or <see langword="null"/> for none.</param>
    /// <param name="count">How much the routine had to do, written when <paramref name="countName"/> is given.</param>
    /// <param name="cause">What made the routine run, written as <c>cause=</c>, or <see langword="null"/> for none.</param>
    public static void Note(ReadOnlySpan<long> marks, ReadOnlySpan<string> steps, string source, string tag, string? countName = null, long count = 0L, string? cause = null) {
        if ((marks[^1] - marks[0]) < LongTicks) { return; }

        var line = Open(marks: marks, tag: tag);

        if (cause is not null) { _ = line.Append(value: " cause=").Append(value: cause); }
        if (countName is not null) { _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" {countName}={count}"); }
        Close(line: line, marks: marks, source: source, steps: steps);
    }
    /// <summary>Writes the line, naming several counts of what the routine had to do, when the marks span 10 ms or
    /// more.</summary>
    /// <param name="marks">The timestamps: one before the first step and one after each step.</param>
    /// <param name="steps">The steps' names, one fewer than <paramref name="marks"/>.</param>
    /// <param name="source">The diagnostic source the line is written to, such as <c>Puck.SdfVm</c>.</param>
    /// <param name="tag">The line's opening words, naming the routine.</param>
    /// <param name="countNames">The counts' names, one for each of <paramref name="counts"/>.</param>
    /// <param name="counts">How much the routine had to do, by each name.</param>
    public static void Note(ReadOnlySpan<long> marks, ReadOnlySpan<string> steps, string source, string tag, ReadOnlySpan<string> countNames, ReadOnlySpan<long> counts) {
        if ((marks[^1] - marks[0]) < LongTicks) { return; }

        var line = Open(marks: marks, tag: tag);

        for (var index = 0; (index < Math.Min(val1: countNames.Length, val2: counts.Length)); index++) {
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" {countNames[index]}={counts[index]}");
        }
        Close(line: line, marks: marks, source: source, steps: steps);
    }

    private static StringBuilder Open(ReadOnlySpan<long> marks, string tag) =>
        new(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{tag} {Stopwatch.GetElapsedTime(startingTimestamp: marks[0], endingTimestamp: marks[^1]).TotalMilliseconds:0.0}ms"));
    private static void Close(StringBuilder line, ReadOnlySpan<long> marks, ReadOnlySpan<string> steps, string source) {
        for (var step = 0; (step < steps.Length); step++) {
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" {steps[step]}={Stopwatch.GetElapsedTime(startingTimestamp: marks[step], endingTimestamp: marks[(step + 1)]).TotalMilliseconds:0.0}");
        }
        EngineDiagnostics.For(source: source)?.WriteLine(value: line.ToString());
    }
}
