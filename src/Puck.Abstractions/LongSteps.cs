using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Puck.Abstractions;

/// <summary>Names the steps of a routine that ran long on a thread that holds the frame. The routine takes a
/// <see cref="Stopwatch"/> timestamp before its first step and after each; a run shorter than 10 ms pays only the
/// timestamps. A run of 10 ms or more is counted under its routine's tag, and writes one line to its source's diagnostics
/// (<see cref="EngineDiagnostics.For"/>) with each step's milliseconds when it is the routine's longest of the minute so
/// far, so the run worth finding a fault by is named and a stream of runs alike is not. Once a minute has passed since a
/// routine's first counted run, its next counted run first writes the minute's count: how many ran 10 ms or more, how
/// many were hitches of <see cref="HitchMilliseconds"/> or more, and the longest.</summary>
public static class LongSteps {
    /// <summary>The milliseconds at or past which a run is a hitch a player sees, which a minute's count counts
    /// apart.</summary>
    public const double HitchMilliseconds = 50d;

    private static readonly long LongTicks = (Stopwatch.Frequency / 100L);
    private static readonly long HitchTicks = ((long)(Stopwatch.Frequency * (HitchMilliseconds / 1000d)));
    private static readonly long WindowTicks = (Stopwatch.Frequency * 60L);
    private static readonly ConcurrentDictionary<string, Tally> Tallies = new(comparer: StringComparer.Ordinal);

    // One routine's minute: when it began, its counted runs and hitches, and the longest hitch named.
    private sealed class Tally(long start) {
        public long Start { get; set; } = start;
        public int Runs { get; set; }
        public int Hitches { get; set; }
        public long Longest { get; set; }
    }

    /// <summary>Counts the run when the marks span 10 ms or more, and names its steps when it is the minute's longest so
    /// far.</summary>
    /// <param name="marks">The timestamps: one before the first step and one after each step.</param>
    /// <param name="steps">The steps' names, one fewer than <paramref name="marks"/>.</param>
    /// <param name="source">The diagnostic source the line is written to, such as <c>Puck.SdfVm</c>.</param>
    /// <param name="tag">The line's opening words, naming the routine.</param>
    /// <param name="countName">The name of how much the routine had to do, or <see langword="null"/> for none.</param>
    /// <param name="count">How much the routine had to do, written when <paramref name="countName"/> is given.</param>
    /// <param name="cause">What made the routine run, written as <c>cause=</c>, or <see langword="null"/> for none.</param>
    public static void Note(ReadOnlySpan<long> marks, ReadOnlySpan<string> steps, string source, string tag, string? countName = null, long count = 0L, string? cause = null) {
        if (!Counts(marks: marks, source: source, tag: tag)) { return; }

        var line = Open(marks: marks, tag: tag);

        if (cause is not null) { _ = line.Append(value: " cause=").Append(value: cause); }
        if (countName is not null) { _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" {countName}={count}"); }
        Close(line: line, marks: marks, source: source, steps: steps);
    }
    /// <summary>Counts the run when the marks span 10 ms or more, and names its steps and several counts of what it had
    /// to do when it is the minute's longest so far.</summary>
    /// <param name="marks">The timestamps: one before the first step and one after each step.</param>
    /// <param name="steps">The steps' names, one fewer than <paramref name="marks"/>.</param>
    /// <param name="source">The diagnostic source the line is written to, such as <c>Puck.SdfVm</c>.</param>
    /// <param name="tag">The line's opening words, naming the routine.</param>
    /// <param name="countNames">The counts' names, one for each of <paramref name="counts"/>.</param>
    /// <param name="counts">How much the routine had to do, by each name.</param>
    public static void Note(ReadOnlySpan<long> marks, ReadOnlySpan<string> steps, string source, string tag, ReadOnlySpan<string> countNames, ReadOnlySpan<long> counts) {
        if (!Counts(marks: marks, source: source, tag: tag)) { return; }

        var line = Open(marks: marks, tag: tag);

        for (var index = 0; (index < Math.Min(val1: countNames.Length, val2: counts.Length)); index++) {
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" {countNames[index]}={counts[index]}");
        }
        Close(line: line, marks: marks, source: source, steps: steps);
    }

    // Counts a run of 10 ms or more under its tag, writing the routine's previous minute first once a minute has passed,
    // and answers whether the run is longer than any this minute.
    private static bool Counts(ReadOnlySpan<long> marks, string source, string tag) {
        var span = (marks[^1] - marks[0]);

        if (span < LongTicks) { return false; }

        var now = marks[^1];
        var tally = Tallies.GetOrAdd(key: tag, valueFactory: static (_, start) => new Tally(start: start), factoryArgument: marks[0]);
        string? minute = null;
        bool names;

        lock (tally) {
            if (((now - tally.Start) >= WindowTicks) && (tally.Runs > 0)) {
                minute = string.Create(provider: CultureInfo.InvariantCulture, handler: $"{tag}: {tally.Runs} run(s) of 10 ms or more in {Stopwatch.GetElapsedTime(startingTimestamp: tally.Start, endingTimestamp: now).TotalSeconds:0} s, {tally.Hitches} of {HitchMilliseconds:0} ms or more, the longest {(tally.Longest * 1000d / Stopwatch.Frequency):0.0} ms");
                tally.Start = marks[0];
                tally.Runs = 0;
                tally.Hitches = 0;
                tally.Longest = 0L;
            }

            tally.Runs++;
            names = (span > tally.Longest);
            if (span >= HitchTicks) { tally.Hitches++; }
            if (span > tally.Longest) { tally.Longest = span; }
        }
        if (minute is not null) { EngineDiagnostics.For(source: source)?.WriteLine(value: minute); }

        return names;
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
