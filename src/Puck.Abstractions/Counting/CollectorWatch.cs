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
    private const int GcStartEventId = 1;
    private const int RestartBeginEventId = 7;
    private const int SuspendBeginEventId = 9;
    private const int SuspendEndEventId = 8;
    // GCStart's Type and Reason values the reading counts: a blocking collection outside a background one, and a
    // collection the process induced (GC.Collect, forced or not).
    private const uint NonConcurrentType = 0u;
    private const uint InducedNotForcedReason = 7u;
    private const uint InducedReason = 1u;
    // GCSuspendEEBegin's Reason values for a collection and for its preparation (SUSPEND_FOR_GC, SUSPEND_FOR_GC_PREP).
    private const ulong SuspendForCollection = 1UL;
    private const ulong SuspendForCollectionPreparation = 6UL;
    private const int TypesNamed = 6;

    private static readonly Lock Gate = new();

    private static Listener? Watching;

    /// <summary>Starts the process's listener, once; later calls do nothing.</summary>
    public static void Start() {
        lock (Gate) { Watching ??= new Listener(); }
    }

    // Hands each allocation the runtime samples (its OS thread, type name and size) to a subscriber until the returned
    // subscription is disposed, starting the watch. The process keeps one listener on the runtime's events for every
    // reader of them (AllocationWindow's diagnosis among them), since a second listener's enabling or disposal changes
    // what the runtime delivers to the first.
    internal static IDisposable Subscribe(Action<long, string, long> sample) {
        Start();
        return Watching!.Subscribe(sample: sample);
    }

    /// <summary>Reads the totals since the listener started, or a zero reading before it has.</summary>
    /// <returns>The reading.</returns>
    public static CollectorReading Read() => (Volatile.Read(location: ref Watching)?.Read() ?? default);
    /// <summary>Describes what the collections between two readings spent and what the process allocated meanwhile, as
    /// <c>key:value</c> pairs: the pauses, their suspension and work in seconds and the longest of each among those
    /// pauses in milliseconds, the blocking full collections and the induced ones, the runtime's other suspensions and
    /// what they stood, then the types sampled most by bytes.</summary>
    /// <param name="since">The earlier reading.</param>
    /// <returns>One comma-separated clause, or <c>unwatched</c> before <see cref="Start"/>.</returns>
    public static string Describe(in CollectorReading since) {
        if (Volatile.Read(location: ref Watching) is not { } listener) { return "unwatched"; }

        var now = listener.Read();
        var builder = new StringBuilder();

        var (mostSuspend, mostWork) = listener.MostBetween(first: since.Pauses, end: now.Pauses);

        _ = builder.Append(provider: CultureInfo.InvariantCulture,
            handler: $"pauses:{(now.Pauses - since.Pauses)},suspend:{Seconds(ticks: (now.SuspendTicks - since.SuspendTicks)):0.00}s/most:{Milliseconds(ticks: mostSuspend):0.0}ms,work:{Seconds(ticks: (now.WorkTicks - since.WorkTicks)):0.00}s/most:{Milliseconds(ticks: mostWork):0.0}ms,blocking-full:{(now.BlockingFull - since.BlockingFull)},induced:{(now.Induced - since.Induced)},other-suspensions:{(now.OtherSuspensions - since.OtherSuspensions)}/{Seconds(ticks: (now.OtherTicks - since.OtherTicks)):0.00}s");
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
        private bool m_forCollection;
        private CollectorReading m_reading;

        // The latest pauses' suspension and work, by pause number modulo the ring, so a window's longest of each reads
        // the pauses in that window alone, not the longest since the listener started.
        private readonly long[] m_suspends = new long[PauseRing];
        private readonly long[] m_works = new long[PauseRing];

        private const int PauseRing = 4096;

        // The subscribers each allocation sample is handed to, replaced whole on each change so delivery reads one array
        // without the gate.
        private Action<long, string, long>[] m_subscribers = [];

        public IDisposable Subscribe(Action<long, string, long> sample) {
            lock (m_gate) { m_subscribers = [.. m_subscribers, sample]; }
            return new Subscription(listener: this, sample: sample);
        }

        private sealed class Subscription(Listener listener, Action<long, string, long> sample) : IDisposable {
            public void Dispose() {
                lock (listener.m_gate) { listener.m_subscribers = [.. listener.m_subscribers.Where(predicate: other => !ReferenceEquals(objA: other, objB: sample))]; }
            }
        }

        // The longest suspension and work among pauses numbered [first, end), as far back as the ring holds.
        public (long Suspend, long Work) MostBetween(long first, long end) {
            lock (m_gate) {
                var (suspend, work) = (0L, 0L);

                for (var pause = Math.Max(val1: first, val2: (end - PauseRing)); (pause < end); pause++) {
                    suspend = Math.Max(val1: suspend, val2: m_suspends[((int)(pause % PauseRing))]);
                    work = Math.Max(val1: work, val2: m_works[((int)(pause % PauseRing))]);
                }
                return (suspend, work);
            }
        }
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
            if (RuntimeEvents.IsRuntime(eventSource: eventSource)) {
                EnableEvents(eventSource: eventSource, level: EventLevel.Informational, matchAnyKeyword: ((EventKeywords)(RuntimeEvents.GcKeyword | RuntimeAllocationSampling.Keyword)));
            }
        }
        protected override void OnEventWritten(EventWrittenEventArgs eventData) {
            // The event's own time, taken where it was raised; the dispatch to this thread comes later by an amount that
            // varies, so the time of delivery would mistime every span. It stays in the timestamp's own ticks, and only a
            // span is scaled to Stopwatch ticks: scaling the time itself overflows where Stopwatch counts nanoseconds
            // (Linux, a factor of 100), which made every event read one saturated time and every span zero.
            var at = eventData.TimeStamp.Ticks;

            lock (m_gate) {
                switch (eventData.EventId) {
                    case SuspendBeginEventId:
                        // The runtime stops its threads for more than a collection (tiered compilation's call counting,
                        // a debugger, a profiler): only a collection's, or its preparation's, is a collector pause.
                        m_suspendBegan = at;
                        m_suspendEnded = 0L;
                        m_forCollection = (Field(eventData: eventData, name: "Reason") is SuspendForCollection or SuspendForCollectionPreparation);
                        break;
                    case SuspendEndEventId:
                        if (m_suspendBegan == 0L) { break; }
                        m_suspendEnded = at;
                        break;
                    case RestartBeginEventId:
                        if ((m_suspendBegan == 0L) || (m_suspendEnded == 0L)) { break; }

                        var suspend = StopwatchTicks(span: Math.Max(val1: 0L, val2: (m_suspendEnded - m_suspendBegan)));
                        var work = StopwatchTicks(span: Math.Max(val1: 0L, val2: (at - m_suspendEnded)));

                        if (m_forCollection) {
                            var pause = ((int)(m_reading.Pauses % PauseRing));

                            (m_suspends[pause], m_works[pause]) = (suspend, work);
                            m_reading = m_reading with { Pauses = (m_reading.Pauses + 1L), SuspendTicks = (m_reading.SuspendTicks + suspend), WorkTicks = (m_reading.WorkTicks + work) };
                        } else {
                            m_reading = m_reading with { OtherSuspensions = (m_reading.OtherSuspensions + 1L), OtherTicks = ((m_reading.OtherTicks + suspend) + work) };
                        }
                        (m_suspendBegan, m_suspendEnded) = (0L, 0L);
                        break;
                    case GcStartEventId:
                        var depth = Field(eventData: eventData, name: "Depth");
                        var reason = Field(eventData: eventData, name: "Reason");
                        var type = Field(eventData: eventData, name: "Type");

                        if ((depth == 2u) && (type == NonConcurrentType)) { m_reading = m_reading with { BlockingFull = (m_reading.BlockingFull + 1L) }; }
                        if (reason is InducedReason or InducedNotForcedReason) { m_reading = m_reading with { Induced = (m_reading.Induced + 1L) }; }
                        break;
                    case RuntimeAllocationSampling.EventId:
                        if (RuntimeEvents.Field(eventData: eventData, name: "TypeName") is string name) {
                            // Each sample stands for about one sampling distance of allocation, whatever its own size, and
                            // is kept under its type and the kind of thread that made it (its registered name less any
                            // worker index), so a type a reading names also names who allocates it.
                            var key = string.Concat(str0: name, str1: "@", str2: ThreadKind(name: RuntimeEvents.ThreadNameOf(osThreadId: eventData.OSThreadId)));

                            m_types[key] = (m_types.GetValueOrDefault(key: key) + RuntimeAllocationSampling.Weight(objectSize: ((long)Field(eventData: eventData, name: "ObjectSize"))));
                        }
                        break;
                }
            }
            if (eventData.EventId != RuntimeAllocationSampling.EventId) { return; }

            var subscribers = Volatile.Read(location: ref m_subscribers);

            if (subscribers.Length == 0) { return; }

            var sampled = ((RuntimeEvents.Field(eventData: eventData, name: "TypeName") as string) ?? "?");
            var bytes = ((long)Field(eventData: eventData, name: "ObjectSize"));

            foreach (var subscriber in subscribers) { subscriber(arg1: eventData.OSThreadId, arg2: sampled, arg3: bytes); }
        }

        // A span of TimeSpan ticks in Stopwatch ticks.
        private static long StopwatchTicks(long span) => ((long)(span * (Stopwatch.Frequency / ((double)TimeSpan.TicksPerSecond))));
        // A thread's name less a trailing worker index ("Puck job worker 3" reads "Puck job worker").
        private static string ThreadKind(string name) => name.TrimEnd(trimChars: "0123456789 ".ToCharArray());
        // A numeric payload field, zero where the event carries none.
        private static ulong Field(EventWrittenEventArgs eventData, string name) =>
            ((RuntimeEvents.Field(eventData: eventData, name: name) is { } value) ? Convert.ToUInt64(value: value, provider: CultureInfo.InvariantCulture) : 0UL);
    }
}
/// <summary>What <see cref="CollectorWatch"/> has seen since it started: the collector pauses timed and the stopwatch ticks
/// they spent suspending threads and working, the blocking full collections, the induced ones, the runtime's other
/// suspensions (tiered compilation, a debugger, a profiler) and their ticks, and the bytes sampled by type. The longest
/// pause of a window is read from the watch (<see cref="CollectorWatch.Describe"/>), never from one reading.</summary>
/// <param name="Pauses">The collector pauses timed from suspension to restart.</param>
/// <param name="SuspendTicks">The <see cref="Stopwatch"/> ticks those pauses spent suspending the managed threads.</param>
/// <param name="WorkTicks">The <see cref="Stopwatch"/> ticks they spent collecting while the threads stood.</param>
/// <param name="BlockingFull">The full collections that ran blocking rather than in the background.</param>
/// <param name="Induced">The collections the process asked for.</param>
/// <param name="OtherSuspensions">The runtime's suspensions for anything but a collection.</param>
/// <param name="OtherTicks">The <see cref="Stopwatch"/> ticks those stood, from suspension to restart.</param>
/// <param name="Types">The bytes sampled by type name, or <see langword="null"/> for a zero reading.</param>
public readonly record struct CollectorReading(long Pauses, long SuspendTicks, long WorkTicks, long BlockingFull, long Induced, long OtherSuspensions, long OtherTicks, IReadOnlyDictionary<string, long>? Types = null);
