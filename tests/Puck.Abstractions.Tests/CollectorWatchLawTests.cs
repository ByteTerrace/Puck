using Puck.Abstractions.Counting;
using Puck.Testing;

namespace Puck.Abstractions.Tests;

/// <summary>
/// Laws for <see cref="CollectorWatch"/>: an induced collection after the watch starts is timed as a pause, split into
/// its suspension and its work, and counted as induced, and the bytes a body allocates are sampled under their type.
/// </summary>
public sealed class CollectorWatchLawTests {
    private static object? Sink;

    // The type the allocating body makes; its name is what the sampled types must carry.
    private sealed class WatchedAllocation {
        public long Payload { get; } = 1L;
    }

    [Fact]
    public void AnInducedCollectionIsTimedAndTheAllocatingTypeIsSampled() {
        CollectorWatch.Start();

        var before = CollectorWatch.Read();

        // Other laws can fill every place in the summary before our first sample arrives.
        const int Bytes = (6 << 20);

        Sink = new byte[Bytes];
        Sink = new short[(Bytes / sizeof(short))];
        Sink = new int[(Bytes / sizeof(int))];
        Sink = new long[(Bytes / sizeof(long))];
        Sink = new float[(Bytes / sizeof(float))];
        Sink = new double[(Bytes / sizeof(double))];

        // Several sampling distances' worth of one type, so the runtime samples it.
        for (var index = 0; (index < 100_000); index++) { Sink = new WatchedAllocation(); }
        GC.Collect(blocking: true, generation: 0, mode: GCCollectionMode.Forced);

        // Allocation and collection events arrive asynchronously. Describe names just the six
        // largest deltas, while each reading retains every sampled type and thread kind.
        TestLiveness.Until(reason: () => $"Waiting for an induced pause and a new {nameof(WatchedAllocation)} sample. {CollectorWatch.Describe(since: in before)}", step: () => {
            var after = CollectorWatch.Read();

            return ((after.Pauses > before.Pauses) && (after.Induced > before.Induced) && (after.WorkTicks > before.WorkTicks) &&
                after.Types!.Any(predicate: pair => (pair.Key.Contains(value: (nameof(WatchedAllocation) + "@"), comparisonType: StringComparison.Ordinal) &&
                    (pair.Value > before.Types!.GetValueOrDefault(key: pair.Key)))));
        });
        // A window holding no pause reads no longest pause either: the longest is the window's, never the process's.
        // Another law's collection on another thread may land in the window, which then proves nothing.
        var quiet = CollectorWatch.Read();
        var described = CollectorWatch.Describe(since: in quiet);

        if (CollectorWatch.Read().Pauses == quiet.Pauses) { Assert.StartsWith(actualString: described, expectedStartString: "pauses:0,suspend:0.00s/most:0.0ms,work:0.00s/most:0.0ms"); }
        GC.KeepAlive(obj: Sink);
    }
}
