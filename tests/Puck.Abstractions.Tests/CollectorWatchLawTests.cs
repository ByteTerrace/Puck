using Puck.Abstractions.Counting;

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
        const int Bytes = (10 << 20);
        Sink = new byte[Bytes];
        Sink = new short[Bytes / sizeof(short)];
        Sink = new int[Bytes / sizeof(int)];
        Sink = new long[Bytes / sizeof(long)];
        Sink = new float[Bytes / sizeof(float)];
        Sink = new double[Bytes / sizeof(double)];

        // Several sampling distances' worth of one type, so the runtime samples it.
        for (var index = 0; (index < 200_000); index++) { Sink = new WatchedAllocation(); }
        GC.Collect(generation: 0, mode: GCCollectionMode.Forced, blocking: true);

        CollectorReading after = default;
        var deadline = (Environment.TickCount64 + 5_000L);

        // Collection and allocation events arrive asynchronously. Another thread can finish an
        // induced collection before the listener has received this body's allocation samples.
        string report;
        do {
            after = CollectorWatch.Read();
            report = CollectorWatch.Describe(since: in before);
            if (after.Pauses > before.Pauses && after.Induced > before.Induced &&
                after.WorkTicks > before.WorkTicks && report.Contains(nameof(WatchedAllocation), StringComparison.Ordinal)) {
                break;
            }
            Thread.Sleep(millisecondsTimeout: 20);
        } while (Environment.TickCount64 < deadline);

        Assert.True(condition: (after.Pauses > before.Pauses), userMessage: CollectorWatch.Describe(since: in before));
        Assert.True(condition: (after.Induced > before.Induced), userMessage: CollectorWatch.Describe(since: in before));
        Assert.True(condition: ((after.WorkTicks - before.WorkTicks) > 0L), userMessage: CollectorWatch.Describe(since: in before));
        Assert.Contains(expectedSubstring: nameof(WatchedAllocation), actualString: report);
        // A window holding no pause reads no longest pause either: the longest is the window's, never the process's.
        // Another law's collection on another thread may land in the window, which then proves nothing.
        var quiet = CollectorWatch.Read();
        var described = CollectorWatch.Describe(since: in quiet);

        if (CollectorWatch.Read().Pauses == quiet.Pauses) { Assert.StartsWith(expectedStartString: "pauses:0,suspend:0.00s/most:0.0ms,work:0.00s/most:0.0ms", actualString: described); }
        GC.KeepAlive(obj: Sink);
    }
}
