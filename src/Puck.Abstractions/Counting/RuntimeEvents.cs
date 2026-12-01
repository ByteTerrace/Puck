using System.Diagnostics.Tracing;

namespace Puck.Abstractions.Counting;

// The .NET runtime's event source as the in-process listeners read it (AllocationWindow's diagnosis, CollectorWatch):
// its name, the keywords and event ids they enable, and a payload field read by name.
internal static class RuntimeEvents {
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
