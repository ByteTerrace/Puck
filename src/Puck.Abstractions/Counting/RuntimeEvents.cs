using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Runtime.InteropServices;

namespace Puck.Abstractions.Counting;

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
    // The AllocationSampled event (303) under its keyword: about one allocation sampled per SamplingDistanceBytes
    // allocated.
    public const long AllocationSamplingKeyword = 0x80000000000L;
    public const int AllocationSampledEventId = 303;
    public const long SamplingDistanceBytes = (100L * 1024L);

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
