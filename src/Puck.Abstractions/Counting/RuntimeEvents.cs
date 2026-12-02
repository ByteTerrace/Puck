using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Runtime.InteropServices;

namespace Puck.Abstractions.Counting;

/// <summary>The .NET runtime's randomized allocation sampling: the <c>AllocationSampled</c> event under its own keyword
/// of <c>Microsoft-Windows-DotNETRuntime</c>, about one allocation sampled per <see cref="DistanceBytes"/> allocated.
/// While any session in a process enables <see cref="Keyword"/> (the World's <see cref="CollectorWatch"/> does from its
/// start), the runtime raises <c>AllocationSampled</c> in place of <c>GCAllocationTick</c> for every session, so a reader
/// of another process's allocation enables this keyword and reads this event, keeping <c>GCAllocationTick</c> for a
/// process where no session does.</summary>
public static class RuntimeAllocationSampling {
    /// <summary>The keyword that enables the event.</summary>
    public const long Keyword = 0x80000000000L;
    /// <summary>The event's id.</summary>
    public const int EventId = 303;
    /// <summary>The mean distance, in bytes allocated, between two samples.</summary>
    public const long DistanceBytes = (100L * 1024L);

    /// <summary>Returns the bytes one sample stands for: a sampling distance, or the object itself when it is larger
    /// (an object larger than the distance is sampled about every time it is allocated).</summary>
    /// <param name="objectSize">The size, in bytes, of the sampled object.</param>
    /// <returns>The bytes the sample stands for.</returns>
    public static long Weight(long objectSize) => Math.Max(val1: objectSize, val2: DistanceBytes);
}

// The .NET runtime's event source as the in-process listeners read it (AllocationWindow's diagnosis, CollectorWatch):
// its name, the keywords and event ids they enable, and a payload field read by name; and the operating-system thread
// ids its events carry, with the names Puck's own threads registered for them (HostThreads).
internal static class RuntimeEvents {
    // The names of the threads HostThreads started, by operating-system id, so an event's OSThreadId names the thread.
    private static readonly ConcurrentDictionary<long, string> ThreadNames = new();

    // Registers the calling thread's name under its operating-system id; on the thread, as it starts.
    public static void NameCurrentThread(string name) {
        if (CurrentOsThreadId() is not 0L and var id) { ThreadNames[id] = name; }
    }
    // The name a thread registered, or "unnamed" for one HostThreads did not start (the .NET thread pool's).
    public static string ThreadNameOf(long osThreadId) => ThreadNames.GetValueOrDefault(key: osThreadId, defaultValue: "unnamed");
    // The calling thread's operating-system id, which the runtime's events carry as OSThreadId; zero where the platform
    // offers no cheap read.
    public static long CurrentOsThreadId() {
        try {
            if (OperatingSystem.IsWindows()) { return NativeThread.GetCurrentThreadIdWindows(); }
            if (OperatingSystem.IsLinux()) { return NativeThread.GetCurrentThreadIdLinux(); }
        } catch (Exception exception) when ((exception is DllNotFoundException or EntryPointNotFoundException)) {
            // A C library without gettid (glibc before 2.30) names no thread.
        }
        return 0L;
    }
    private static class NativeThread {
        [DllImport(dllName: "kernel32", EntryPoint = "GetCurrentThreadId")]
        public static extern uint GetCurrentThreadIdWindows();
        [DllImport(dllName: "libc", EntryPoint = "gettid")]
        public static extern int GetCurrentThreadIdLinux();
    }

    public const string SourceName = "Microsoft-Windows-DotNETRuntime";
    public const long GcKeyword = 0x1L;

    // Whether a created source is the runtime's.
    public static bool IsRuntime(EventSource eventSource) => string.Equals(a: eventSource.Name, b: SourceName, comparisonType: StringComparison.Ordinal);
    // An event's payload field by name, or null where it carries none.
    public static object? Field(EventWrittenEventArgs eventData, string name) {
        if ((eventData.Payload is not { } payload) || (eventData.PayloadNames is not { } names)) { return null; }
        for (var index = 0; (index < names.Count); index++) {
            if (string.Equals(a: names[index], b: name, comparisonType: StringComparison.Ordinal)) { return payload[index]; }
        }
        return null;
    }
}
