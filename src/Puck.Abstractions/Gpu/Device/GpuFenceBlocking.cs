using System.Diagnostics;

namespace Puck.Abstractions.Gpu;

/// <summary>The time the calling thread has spent blocked in submission-fence waits (<see cref="IGpuSubmissionFence.Wait"/>,
/// through <see cref="GpuBatchedSubmissionFence"/>, the one door every backend's fence waits pass), so a reading of the
/// thread's frame can tell work it did from time it spent waiting for the device to finish earlier work. Per thread:
/// a reader takes two readings on the thread whose waits it attributes and differences them. Presenter waits for the
/// swap chain are not submission fences and are not counted here.</summary>
public static class GpuFenceBlocking {
    [ThreadStatic] internal static GpuBatchedSubmissionFence? Current;

    [ThreadStatic] private static long BlockedTicks;
    [ThreadStatic] private static long LongestTicks;
    [ThreadStatic] private static string? LongestSite;

    // A wait at least this long records where it blocked: rare, so the stack walk it costs lands only on a stall.
    private static readonly long SiteTicks = (Stopwatch.Frequency / 50L);
    private const int SiteFrames = 4;

    /// <summary>Gets the calling thread's total blocked time so far, in <see cref="Stopwatch"/> timestamp ticks.</summary>
    public static long Blocked => BlockedTicks;

    /// <summary>Takes the calling thread's longest wait of at least 20 ms since the last take, and the methods it blocked
    /// under (the nearest frames outside the fence's own types, innermost first), then forgets it.</summary>
    /// <returns>The wait in <see cref="Stopwatch"/> timestamp ticks and its site, or zero and <see langword="null"/>
    /// when no wait reached 20 ms.</returns>
    public static (long Ticks, string? Site) TakeLongest() {
        var taken = (LongestTicks, LongestSite);

        (LongestTicks, LongestSite) = (0L, null);
        return taken;
    }

    internal static void Add(long ticks) {
        BlockedTicks += ticks;
        if ((ticks >= SiteTicks) && (ticks > LongestTicks)) {
            (LongestTicks, LongestSite) = (ticks, SiteNow(limit: SiteFrames));
        }
    }
    // A stall reported from inside the native wait needs room for the backend's own stack, too.
    internal static string SiteNow(int limit = 10) {
        try {
            var names = new List<string>(capacity: limit);
            foreach (var frame in new StackTrace(fNeedFileInfo: false).GetFrames()) {
                if ((frame.GetMethod() is not { DeclaringType: { } type } method) || (type.Namespace == typeof(GpuFenceBlocking).Namespace)) { continue; }
                names.Add(item: $"{type.Name}.{method.Name}");
                if (names.Count == limit) { break; }
            }
            return string.Join(separator: " < ", values: names);
        } catch (Exception) {
            // Missing stack metadata must never interrupt a live wait or prevent retirement.
            return "unavailable";
        }
    }
}
