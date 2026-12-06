using System.Diagnostics;
using System.Globalization;
using System.Text;
using Puck.Abstractions;

namespace Puck.SdfVm;

// Names the steps of a frame-thread routine that ran long: the routine takes a timestamp before its first step and after
// each, and a run of LongTicks (10 ms) or more writes one diagnostic line with each step's milliseconds. A frame thread holding
// the frame that long is a defect to find, and the line says where; a run under it pays only the timestamps.
internal static class SdfLongSteps {
    private static readonly long LongTicks = (Stopwatch.Frequency / 100L);

    // Writes the line when the marks (one before the first step and one after each step) span LongTicks or more, with a
    // count the routine names (how much it had to do) when countName is given.
    public static void Note(ReadOnlySpan<long> marks, ReadOnlySpan<string> steps, string tag, string? countName = null, long count = 0L) {
        if ((marks[^1] - marks[0]) < LongTicks) { return; }

        var line = new StringBuilder(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{tag} {Stopwatch.GetElapsedTime(startingTimestamp: marks[0], endingTimestamp: marks[^1]).TotalMilliseconds:0.0}ms"));

        if (countName is not null) { _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" {countName}={count}"); }

        for (var step = 0; (step < steps.Length); step++) {
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" {steps[step]}={Stopwatch.GetElapsedTime(startingTimestamp: marks[step], endingTimestamp: marks[(step + 1)]).TotalMilliseconds:0.0}");
        }
        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: line.ToString());
    }
}
