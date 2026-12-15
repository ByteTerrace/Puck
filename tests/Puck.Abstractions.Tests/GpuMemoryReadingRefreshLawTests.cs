using Puck.Abstractions.Gpu;

namespace Puck.Abstractions.Tests;

/// <summary>
/// Laws for <see cref="GpuMemoryReadingRefresh"/>, the one refresh rule both backends follow: the first read is due, a
/// signal makes a read due at once, a read is otherwise due once an interval has passed, so usage never goes stale
/// behind a budget-change event that never fires, and the serial moves for a changed budget or segments, never for usage
/// alone, continuing from a predecessor's.
/// </summary>
public sealed class GpuMemoryReadingRefreshLawTests {
    private static GpuSegmentReading[] Readings(GpuMemorySegments segments, ulong budget, ulong usage) =>
        [.. segments.Segments.Select(selector: segment => new GpuSegmentReading(AvailableForReservation: null, Budget: budget, CurrentReservation: null, Segment: segment, Usage: usage))];

    [Fact]
    public void AnIdenticalReadingAdvancesTheClockWithoutCopyingTheSegments() {
        var segments = GpuMemorySegments.FromDirectX(profile: default);
        var refresh = new GpuMemoryReadingRefresh(serial: 0);
        var work = Readings(segments, 1000, 23);
        refresh.Publish(segments, work, false, 0);
        var first = refresh.Reading;
        var interval = GpuMemoryReadingRefresh.Interval;
        Assert.Equal(0L, Puck.Abstractions.Counting.AllocationWindow.Least(() => {
            refresh.Publish(segments, work, false, interval);
            _ = refresh.Reading;
        }));
        Assert.False(refresh.Due(interval, false));

        work[0] = work[0] with { CurrentReservation = 42UL };
        Assert.Same(first, refresh.Reading);
        refresh.Publish(segments, work, false, interval * 2);
        var next = refresh.Reading;
        Assert.Null(first.Segments[0].CurrentReservation);
        Assert.Equal(42UL, next.Segments[0].CurrentReservation);
        Assert.Equal(first.Serial, next.Serial);
    }

    [Fact]
    public void UsageIsReadEachIntervalAndOnlyBudgetsMoveTheSerial() {
        var segments = GpuMemorySegments.FromDirectX(profile: default);
        var refresh = new GpuMemoryReadingRefresh(serial: 7UL);
        var interval = GpuMemoryReadingRefresh.Interval;

        Assert.True(condition: refresh.Due(signalled: false, timestamp: 0L));

        refresh.Publish(estimated: false, readings: Readings(budget: 1000UL, segments: segments, usage: 10UL), segments: segments, timestamp: 0L);
        var first = refresh.Reading;

        Assert.Equal(expected: 8UL, actual: first.Serial);
        Assert.False(condition: refresh.Due(signalled: false, timestamp: (interval - 1L)));
        Assert.True(condition: refresh.Due(signalled: true, timestamp: (interval - 1L)));
        Assert.True(condition: refresh.Due(signalled: false, timestamp: interval));

        refresh.Publish(estimated: false, readings: Readings(budget: 1000UL, segments: segments, usage: 900UL), segments: segments, timestamp: interval);
        var usage = refresh.Reading;

        Assert.Equal(expected: (8UL, 900UL), actual: (usage.Serial, usage.Segments[0].Usage!.Value));
        Assert.False(condition: refresh.Due(signalled: false, timestamp: ((2L * interval) - 1L)));

        refresh.Publish(estimated: false, readings: Readings(budget: 800UL, segments: segments, usage: 900UL), segments: segments, timestamp: (2L * interval));
        var budget = refresh.Reading;
        var recreated = GpuMemorySegments.FromDirectX(profile: default);
        refresh.Publish(estimated: false, readings: Readings(budget: 800UL, segments: recreated, usage: 0UL), segments: recreated, timestamp: (3L * interval));
        var device = refresh.Reading;

        Assert.Equal(expected: (9UL, 10UL, 10UL), actual: (budget.Serial, device.Serial, refresh.Serial));
    }
}
