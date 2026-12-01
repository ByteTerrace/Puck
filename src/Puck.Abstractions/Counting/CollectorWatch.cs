using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Text;

namespace Puck.Abstractions.Counting;

/// <summary>
/// Watches the process's garbage collections from the runtime's own events, so a long collector pause names where its
/// time went: in suspending the managed threads (the time from the runtime asking every thread to stop to the last one
/// stopping, which a thread that cannot reach a safe point stretches) or in the collection's own work while they stand
/// (marking, sweeping, compacting, which a large heap or pages the host has paged out stretch). It also samples what the
/// process allocates by type (the runtime's <c>AllocationSampled</c> event, about one allocation per 100 KB allocated),
/// so the types that drive the collections are named. One listener serves the process; it starts on the first
/// <see cref="Start"/> and runs until the process ends. Readings are cumulative from its start and a caller reports the
/// difference of two (<see cref="Read"/>, <see cref="Describe"/>).
/// </summary>
/// <remarks>The events reach the listener on the runtime's dispatch thread, after the collection, so a reading taken
/// during a collection misses it. Each pause is timed by the events' own timestamps: suspension from
/// <c>GCSuspendEEBegin</c> to <c>GCSuspendEEEnd</c>, work from there to <c>GCRestartEEBegin</c>.</remarks>
public static class CollectorWatch {
    private const string RuntimeSourceName = "Microsoft-Windows-DotNETRuntime";
    private const long GcKeyword = 0x1L;
    private const long AllocationSamplingKeyword = 0x80000000000L;
    private const int GcStartEventId = 1;
    private const int RestartBeginEventId = 7;
    private const int SuspendEndEventId = 8;
    private const int SuspendBeginEventId = 9;
    private const int AllocationSampledEventId = 303;
    // GCStart's Type and Reason values the reading counts: a blocking collection outside a background one, and a
    // collection the process induced (GC.Collect, forced or not).
    private const uint NonConcurrentType = 0u;
    private const uint InducedReason = 1u;
    private const uint InducedNotForcedReason = 7u;
    private const int TypesNamed = 6;

    private static readonly Lock Gate = new();
    private static Listener? Watching;

    /// <summary>Starts the process's listener, once; later calls do nothing.</summary>
    public static void Start() {
        lock (Gate) { Watching ??= new Listener(); }
    }

    /// <summary>Reads the totals since the listener started, or a zero reading before it has.</summary>
    /// <returns>The reading.</returns>
    public static CollectorReading Read() => (Volatile.Read(location: ref Watching)?.Read() ?? default);

    /// <summary>Describes what the collections between two readings spent and what the process allocated meanwhile, as
    /// <c>key:value</c> pairs: the pauses, their suspension and work in seconds and the longest of each in milliseconds,
    /// the blocking full collections and the induced ones, then the types sampled most by bytes.</summary>
    /// <param name="since">The earlier reading.</param>
    /// <returns>One comma-separated clause, or <c>unwatched</c> before <see cref="Start"/>.</returns>
    public static string Describe(in CollectorReading since) {
        if (Volatile.Read(location: ref Watching) is not { } listener) { return "unwatched"; }

        var now = listener.Read();
        var builder = new StringBuilder();

        _ = builder.Append(provider: CultureInfo.InvariantCulture,
            handler: $"pauses:{now.Pauses - since.Pauses},suspend:{Seconds(ticks: now.SuspendTicks - since.SuspendTicks):0.00}s/most:{Milliseconds(ticks: now.MostSuspendTicks):0.0}ms,work:{Seconds(ticks: now.WorkTicks - since.WorkTicks):0.00}s/most:{Milliseconds(ticks: now.MostWorkTicks):0.0}ms,blocking-full:{now.BlockingFull - since.BlockingFull},induced:{now.Induced - since.Induced}");
        _ = builder.Append(value: ",sampled:[");
        _ = builder.Append(value: listener.DescribeTypes(since: since.Types, named: TypesNamed));
        _ = builder.Append(value: ']');
        return builder.ToString();
    }

    private static double Seconds(long ticks) => (ticks / ((double)Stopwatch.Frequency));
    private static double Milliseconds(long ticks) => ((ticks * 1000.0) / Stopwatch.Frequency);

    private sealed class Listener : EventListener {
        private readonly Lock m_gate = new();
        private readonly Dictionary<string, long> m_types = new(comparer: StringComparer.Ordinal);
        private long m_suspendBegan;
        private long m_suspendEnded;
        private CollectorReading m_reading;

        public CollectorReading Read() {
            lock (m_gate) { return m_reading with { Types = new Dictionary<string, long>(dictionary: m_types, comparer: StringComparer.Ordinal) }; }
        }
        // The types sampled most by bytes since an earlier reading's copy, each in megabytes as sampled.
        public string DescribeTypes(IReadOnlyDictionary<string, long>? since, int named) {
            List<(string Type, long Bytes)> grown = [];

            lock (m_gate) {
                foreach (var (type, bytes) in m_types) {
                    var before = (((since is not null) && since.TryGetValue(key: type, value: out var earlier)) ? earlier : 0L);

                    if (bytes > before) { grown.Add(item: (type, (bytes - before))); }
                }
            }
            grown.Sort(comparison: static (left, right) => ((right.Bytes.CompareTo(value: left.Bytes) is var order and not 0) ? order : string.CompareOrdinal(strA: left.Type, strB: right.Type)));
            return string.Join(separator: ';', values: grown.Take(count: named).Select(selector: static entry => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{entry.Type}={(entry.Bytes / 1.0e6):0.0}MB")));
        }

        protected override void OnEventSourceCreated(EventSource eventSource) {
            if (string.Equals(a: eventSource.Name, b: RuntimeSourceName, comparisonType: StringComparison.Ordinal)) {
                EnableEvents(eventSource: eventSource, level: EventLevel.Informational, matchAnyKeyword: ((EventKeywords)(GcKeyword | AllocationSamplingKeyword)));
            }
        }
        protected override void OnEventWritten(EventWrittenEventArgs eventData) {
            // The event's own time, taken where it was raised; the dispatch to this thread comes later by an amount that
            // varies, so the time of delivery would mistime every span.
            var at = (long)(eventData.TimeStamp.Ticks * (Stopwatch.Frequency / (double)TimeSpan.TicksPerSecond));

            lock (m_gate) {
                switch (eventData.EventId) {
                    case SuspendBeginEventId:
                        m_suspendBegan = at;
                        break;
                    case SuspendEndEventId:
                        if (m_suspendBegan == 0L) { break; }
                        m_suspendEnded = at;

                        var suspend = Math.Max(val1: 0L, val2: (at - m_suspendBegan));

                        m_reading = m_reading with { SuspendTicks = (m_reading.SuspendTicks + suspend), MostSuspendTicks = Math.Max(val1: m_reading.MostSuspendTicks, val2: suspend) };
                        break;
                    case RestartBeginEventId:
                        if (m_suspendEnded == 0L) { break; }

                        var work = Math.Max(val1: 0L, val2: (at - m_suspendEnded));

                        m_reading = m_reading with { Pauses = (m_reading.Pauses + 1L), WorkTicks = (m_reading.WorkTicks + work), MostWorkTicks = Math.Max(val1: m_reading.MostWorkTicks, val2: work) };
                        (m_suspendBegan, m_suspendEnded) = (0L, 0L);
                        break;
                    case GcStartEventId:
                        var depth = Field(eventData: eventData, name: "Depth");
                        var reason = Field(eventData: eventData, name: "Reason");
                        var type = Field(eventData: eventData, name: "Type");

                        if ((depth == 2u) && (type == NonConcurrentType)) { m_reading = m_reading with { BlockingFull = (m_reading.BlockingFull + 1L) }; }
                        if (reason is InducedReason or InducedNotForcedReason) { m_reading = m_reading with { Induced = (m_reading.Induced + 1L) }; }
                        break;
                    case AllocationSampledEventId:
                        if ((Text(eventData: eventData, name: "TypeName") is { } name) && (Field(eventData: eventData, name: "ObjectSize") is var size)) {
                            // Each sample stands for about one sampling distance of allocation, whatever its own size.
                            m_types[name] = (m_types.GetValueOrDefault(key: name) + Math.Max(val1: (long)size, val2: SamplingDistanceBytes));
                        }
                        break;
                }
            }
        }
        private const long SamplingDistanceBytes = (100L * 1024L);

        private static ulong Field(EventWrittenEventArgs eventData, string name) {
            if ((eventData.Payload is not { } payload) || (eventData.PayloadNames is not { } names)) { return 0UL; }
            for (var index = 0; (index < names.Count); index++) {
                if (string.Equals(a: names[index], b: name, comparisonType: StringComparison.Ordinal)) { return Convert.ToUInt64(value: payload[index], provider: CultureInfo.InvariantCulture); }
            }
            return 0UL;
        }
        private static string? Text(EventWrittenEventArgs eventData, string name) {
            if ((eventData.Payload is not { } payload) || (eventData.PayloadNames is not { } names)) { return null; }
            for (var index = 0; (index < names.Count); index++) {
                if (string.Equals(a: names[index], b: name, comparisonType: StringComparison.Ordinal)) { return payload[index] as string; }
            }
            return null;
        }
    }
}

/// <summary>What <see cref="CollectorWatch"/> has seen since it started: the pauses timed, the stopwatch ticks spent
/// suspending threads and working in all and the longest of each, the blocking full collections, the induced ones, and the
/// bytes sampled by type.</summary>
/// <param name="Pauses">The pauses timed from suspension to restart.</param>
/// <param name="SuspendTicks">The <see cref="Stopwatch"/> ticks spent suspending the managed threads, in all.</param>
/// <param name="MostSuspendTicks">The longest suspension, in <see cref="Stopwatch"/> ticks.</param>
/// <param name="WorkTicks">The <see cref="Stopwatch"/> ticks spent collecting while the threads stood, in all.</param>
/// <param name="MostWorkTicks">The longest such work, in <see cref="Stopwatch"/> ticks.</param>
/// <param name="BlockingFull">The full collections that ran blocking rather than in the background.</param>
/// <param name="Induced">The collections the process asked for.</param>
/// <param name="Types">The bytes sampled by type name, or <see langword="null"/> for a zero reading.</param>
public readonly record struct CollectorReading(long Pauses, long SuspendTicks, long MostSuspendTicks, long WorkTicks, long MostWorkTicks, long BlockingFull, long Induced, IReadOnlyDictionary<string, long>? Types = null);
