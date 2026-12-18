using System.Collections.Concurrent;
using System.Diagnostics;

namespace Puck.Abstractions.Tests;

/// <summary>Laws for <see cref="LongSteps"/>: a run under 10 ms writes nothing, a longer one is counted and named with its
/// steps only when it is the minute's longest so far, and the minute's count is written once a minute has passed. The Deck's first run wrote 2,478 <c>[sdf.pack] long frame</c> lines in eight minutes.</summary>
public sealed class LongStepsLawTests {
    private sealed class Messages : IEngineDiagnosticSink {
        public ConcurrentQueue<string> Lines { get; } = new();

        public void WriteLine(string source, string? value) {
            if (value?.StartsWith(comparisonType: StringComparison.Ordinal, value: "[law.long-steps]") == true) { Lines.Enqueue(item: value); }
        }
    }

    private static long Ticks(double milliseconds) => ((long)((milliseconds * Stopwatch.Frequency) / 1000d));
    private static void Run(long start, double milliseconds, string tag) {
        ReadOnlySpan<long> marks = [start, (start + Ticks(milliseconds: (milliseconds / 2d))), (start + Ticks(milliseconds: milliseconds))];

        LongSteps.Note(marks: marks, source: "Puck.Abstractions", steps: ["first", "second"], tag: tag);
    }

    [Fact]
    public void OnlyTheMinutesLongestRunSoFarIsNamedAndTheMinuteIsCounted() {
        var tag = $"[law.long-steps] {Guid.NewGuid():N}";
        var messages = new Messages();
        var start = Stopwatch.GetTimestamp();

        using (EngineDiagnostics.Capture(sink: messages)) {
            Run(milliseconds: 5d, start: start, tag: tag);
            for (var run = 0; (run < 100); run++) {
                Run(milliseconds: 20d, start: (start + Ticks(milliseconds: (run * 30d))), tag: tag);
            }
            Run(milliseconds: 60d, start: (start + Ticks(milliseconds: 4_000d)), tag: tag);
            Run(milliseconds: 55d, start: (start + Ticks(milliseconds: 5_000d)), tag: tag);
            Run(milliseconds: 80d, start: (start + Ticks(milliseconds: 6_000d)), tag: tag);
            // The first 20 ms run, then the 60 and the 80; the 55 and the 99 runs alike are counted.
            Assert.Equal(expected: 3, actual: messages.Lines.Count);
            Assert.All(collection: messages.Lines, action: static line => Assert.Contains(actualString: line, expectedSubstring: " first="));
            // A minute on, the next counted run writes the minute's count first.
            Run(milliseconds: 20d, start: (start + Ticks(milliseconds: 61_000d)), tag: tag);
        }

        var lines = messages.Lines.ToArray();

        Assert.Equal(expected: 5, actual: lines.Length);
        Assert.StartsWith(expectedStartString: $"{tag}: 103 run(s) of 10 ms or more in 61 s, 3 of 50 ms or more, the longest 80.0 ms", actualString: lines[3]);
        Assert.StartsWith(expectedStartString: $"{tag} 20.0ms first=10.0 second=10.0", actualString: lines[4]);
    }
}
