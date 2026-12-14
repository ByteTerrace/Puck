using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Hosting;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Puck.Launcher;

/// <summary>One host iteration as a <see cref="HostFrameRecording"/> keeps it. Durations are in the timeline's clock
/// ticks (<see cref="HostFrameRecording.Milliseconds"/> converts them).</summary>
public struct HostFrameSample {
    /// <summary>The iteration's start, in ticks since the recording's first iteration began.</summary>
    public long Start;
    /// <summary>The interval from the iteration's start to the next one's.</summary>
    public long Interval;
    /// <summary>Window events and input capture.</summary>
    public long Input;
    /// <summary>The console command drain.</summary>
    public long Commands;
    /// <summary>The fixed-step simulation's whole steps.</summary>
    public long Simulate;
    /// <summary>The presenter's wait for the previous frame's GPU work.</summary>
    public long Begin;
    /// <summary>The render root's frame.</summary>
    public long Produce;
    /// <summary>The capture controller and the present.</summary>
    public long Present;
    /// <summary>The pacer's wait for the next slot.</summary>
    public long Wait;
    /// <summary>The part of <see cref="Produce"/> the frame thread spent blocked waiting for the device (GPU fence
    /// waits).</summary>
    public long ProduceBlocked;
    /// <summary>The part of the iteration outside the pacer's wait that the frame thread spent blocked waiting for the
    /// device (every GPU fence wait through the wait door, the presentation ring's included), <see cref="ProduceBlocked"/>
    /// included: a GPU-bound frame's wait, whichever phase it lands in.</summary>
    public long Blocked;
    /// <summary>Exclusive work at the named render and tick boundaries, in stopwatch ticks.</summary>
    public HostFrameWorkTimes Parts;
    /// <summary>The bytes each named part allocated on the thread that ran it.</summary>
    public HostFrameWorkTimes PartBytes;
    /// <summary>The number of scheduled render nodes.</summary>
    public int ScheduledRenders;
    /// <summary>The residency captures produce ran, by cause.</summary>
    public HostPrepareCounts Captures;
    /// <summary>The residency preparations produce began, by cause.</summary>
    public HostPrepareCounts Prepares;
    internal int FirstWorld;
    internal int WorldCount;
    /// <summary>The garbage collector's pause time inside the iteration.</summary>
    public long Pause;
    /// <summary>How late the pacer woke.</summary>
    public long Late;
    /// <summary>The bytes every thread allocated inside the iteration.</summary>
    public long Allocated;
    /// <summary>The bytes the frame thread allocated inside the iteration.</summary>
    public long ThreadAllocated;
    /// <summary>The fixed steps the iteration ran.</summary>
    public int Steps;
    /// <summary>Generation 0 collections inside the iteration.</summary>
    public int Gen0;
    /// <summary>Generation 1 collections inside the iteration.</summary>
    public int Gen1;
    /// <summary>Generation 2 collections inside the iteration.</summary>
    public int Gen2;
    /// <summary>What <see cref="HostFrameRecording.Flags"/> answered as the iteration closed.</summary>
    public int Flags;
    /// <summary>The simulation tick last completed as the iteration closed, as <see cref="HostFrameRecording.Ticks"/>
    /// answered, or zero when the recording reads none.</summary>
    public ulong Tick;

    /// <summary>Gets the iteration's work: its interval less the pacer's wait and the time it spent blocked on submission
    /// fences (<see cref="Blocked"/>), so a GPU-bound frame reads the same on every backend whichever wait holds it.</summary>
    public readonly long Work => (Interval - Wait - Blocked);
}
/// <summary>The statistics of a span of recorded iterations. Times are milliseconds. An iteration is the host loop's
/// own interval, never the time a frame stood on the display.</summary>
/// <param name="Frames">The iterations in the span.</param>
/// <param name="Seconds">The sum of their intervals.</param>
/// <param name="Interval">The interval's mean, median, 95th, 99th and 99.9th percentile and maximum.</param>
/// <param name="Work">The same of the work, the interval less the pacer's wait and the fence waits
/// (<see cref="HostFrameSample.Work"/>).</param>
/// <param name="Over">Iterations whose work passed the budget.</param>
/// <param name="OverTwice">Iterations whose work passed twice the budget.</param>
/// <param name="Over50">Iterations whose work passed 50 ms.</param>
/// <param name="Over100">Iterations whose work passed 100 ms.</param>
/// <param name="WorstIndex">The index of the iteration with the longest interval, or -1 for an empty span.</param>
/// <param name="PacingDeviation">The standard deviation of the interval.</param>
/// <param name="PacingStep">The mean absolute difference between successive intervals.</param>
/// <param name="Steps">The fixed steps the span ran.</param>
/// <param name="Collections">Collections by generation.</param>
/// <param name="PauseTotal">The collector's pause time in the span.</param>
/// <param name="PauseLongest">The longest pause inside one iteration.</param>
/// <param name="AllocatedPerFrame">The mean bytes every thread allocated per iteration.</param>
/// <param name="Flagged">Iterations whose flags were nonzero.</param>
/// <param name="LongestStall">The longest run of iterations that stepped no tick, in milliseconds.</param>
public sealed record HostFrameStatistics(
    int Frames, double Seconds, HostFrameDistribution Interval, HostFrameDistribution Work, int Over, int OverTwice, int Over50, int Over100, int WorstIndex,
    double PacingDeviation, double PacingStep, long Steps, (int Gen0, int Gen1, int Gen2) Collections, double PauseTotal, double PauseLongest, double AllocatedPerFrame,
    int Flagged, double LongestStall
) {
    /// <summary>Gets frames over seconds, or zero for an empty span.</summary>
    public double AverageRate => ((Seconds > 0.0) ? (Frames / Seconds) : 0.0);
    /// <summary>Gets the 99th percentile interval written as a rate: the 1% low in its percentile form. A span of
    /// fewer than 100 iterations has none.</summary>
    public double? Low1 => (((Frames >= 100) && (Interval.P99 > 0.0)) ? (1000.0 / Interval.P99) : null);
    /// <summary>Gets the 99.9th percentile interval written as a rate. A span of fewer than 1000 iterations has
    /// none.</summary>
    public double? Low01 => (((Frames >= 1000) && (Interval.P999 > 0.0)) ? (1000.0 / Interval.P999) : null);
}
/// <summary>A distribution's summary, in milliseconds.</summary>
/// <param name="Mean">The mean.</param>
/// <param name="P50">The median.</param>
/// <param name="P95">The 95th percentile.</param>
/// <param name="P99">The 99th percentile.</param>
/// <param name="P999">The 99.9th percentile.</param>
/// <param name="Max">The maximum.</param>
public readonly record struct HostFrameDistribution(double Mean, double P50, double P95, double P99, double P999, double Max) {
    internal static HostFrameDistribution Of(double[] sorted, double total) => ((sorted.Length == 0)
        ? default
        : new HostFrameDistribution(
            Max: sorted[^1],
            Mean: (total / sorted.Length),
            P50: OrderStatistics.Quantile(ascending: sorted, fraction: 0.5),
            P95: OrderStatistics.Quantile(ascending: sorted, fraction: 0.95),
            P99: OrderStatistics.Quantile(ascending: sorted, fraction: 0.99),
            P999: OrderStatistics.Quantile(ascending: sorted, fraction: 0.999)
        )
    );
}
/// <summary>
/// A bounded recording of every host iteration over a run: a second sink for the samples <see cref="HostFrameTimeline"/>
/// takes for its ring, kept past the ring's <see cref="HostFrameTimeline.Capacity"/>. Iteration storage doubles as
/// iterations arrive, from <see cref="InitialStorage"/> up to the capacity, so a recording holds what its run recorded
/// rather than the most it could have: a capacity is an upper bound sized for any frame rate, many times what a run
/// usually records. World details are appended for the recorded iterations. An iteration past capacity is counted in
/// <see cref="Dropped"/>, never stored and never hidden.
/// </summary>
/// <remarks>The timeline writes on the host pump; a reader on that thread sees every completed iteration.</remarks>
public sealed class HostFrameRecording : IDisposable {
    /// <summary>The most iterations one recording holds.</summary>
    public const int MaxCapacity = (1 << 20);

    /// <summary>The iterations a recording's storage holds before it first grows.</summary>
    public const int InitialStorage = 4096;

    private readonly record struct NativeWorldWork(int WorldId, int Steps, long Ticks);

    private readonly OwnedBuffer<HostFrameSample> m_samples;
    private readonly OwnedBuffer<NativeWorldWork> m_worlds;
    private readonly List<string> m_worldNames = [];
    private readonly Dictionary<string, int> m_worldIds = new(comparer: StringComparer.Ordinal);
    private HostWorldWork[] m_readScratch = [];
    private int m_worldCount;
    private long m_origin;
    private int m_disposed;

    /// <summary>Creates a recording.</summary>
    /// <param name="capacity">The most iterations to hold, at most <see cref="MaxCapacity"/>.</param>
    /// <param name="reserve">Iterations to reserve before the first sample, up to capacity.</param>
    public HostFrameRecording(int capacity, int reserve = InitialStorage) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: reserve, other: 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: capacity, other: 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: capacity, other: MaxCapacity);

        Capacity = capacity;
        m_samples = new OwnedBuffer<HostFrameSample>(allocator: null, capacity: Math.Min(val1: capacity, val2: reserve));
        m_worlds = new OwnedBuffer<NativeWorldWork>(allocator: null, capacity: 64);
    }

    ~HostFrameRecording() => Dispose();

    /// <summary>Gets the most iterations the recording holds.</summary>
    public int Capacity { get; }
    /// <summary>Gets the iterations held.</summary>
    public int Count { get; private set; }
    /// <summary>Gets the iterations that closed after the recording was full.</summary>
    public long Dropped { get; private set; }
    /// <summary>Gets or sets what each iteration's <see cref="HostFrameSample.Flags"/> reads as it closes: the modes a
    /// reader of the recording must know held. Runs on the host pump every iteration, so it reads fields and nothing
    /// more.</summary>
    public Func<int>? Flags { get; set; }
    /// <summary>Gets or sets the simulation tick last completed, which each iteration's <see cref="HostFrameSample.Tick"/>
    /// reads as it closes. Runs on the host pump every iteration, so it reads a field and nothing more.</summary>
    public Func<ulong>? Ticks { get; set; }
    /// <summary>Gets the clock ticks in a second, set when a timeline starts writing.</summary>
    public long Frequency { get; internal set; } = 1L;
    /// <summary>Gets the held iterations, oldest first.</summary>
    public ReadOnlySpan<HostFrameSample> Samples => m_samples.GetSpan();

    /// <summary>Releases native sample storage and world chunk references held by the recording.</summary>
    public void Dispose() {
        if (Interlocked.Exchange(location1: ref m_disposed, value: 1) != 0) {
            return;
        }
        m_samples.Dispose();
        m_worlds.Dispose();
        m_worldNames.Clear();
        m_worldIds.Clear();
        m_readScratch = [];
        GC.SuppressFinalize(obj: this);
    }

    internal void Add(HostFrameSample sample, long start, ReadOnlySpan<HostWorldWork> worlds = default) {
        if (Count == 0) {
            m_origin = start;
        }
        if (Count == Capacity) {
            Dropped++;

            return;
        }
        if (Count == m_samples.Capacity) {
            m_samples.Reserve(capacity: (int)Math.Min(val1: Capacity, val2: Math.Max(val1: 16L, val2: (2L * m_samples.Capacity))));
        }

        sample.Start = (start - m_origin);
        sample.Flags = (Flags?.Invoke() ?? 0);
        sample.Tick = (Ticks?.Invoke() ?? 0UL);
        if (worlds.Length == 0) {
            sample.FirstWorld = 0;
            sample.WorldCount = 0;
        } else {
            var needed = (m_worldCount + worlds.Length);

            if (needed > m_worlds.Capacity) {
                m_worlds.Reserve(capacity: Math.Max(val1: needed, val2: Math.Max(val1: 64, val2: (m_worlds.Capacity * 2))));
            }
            sample.FirstWorld = m_worldCount;
            sample.WorldCount = worlds.Length;
            foreach (ref readonly var work in worlds) {
                if (!m_worldIds.TryGetValue(key: work.World, value: out var id)) {
                    id = m_worldNames.Count;
                    m_worldNames.Add(item: work.World);
                    m_worldIds.Add(key: work.World, value: id);
                }
                m_worlds.Add(item: new NativeWorldWork(WorldId: id, Steps: work.Steps, Ticks: work.Ticks));
            }
            m_worldCount = needed;
        }
        m_samples.Add(item: sample);
        Count++;
    }

    /// <summary>Gets the per-world timings of one recorded iteration.</summary>
    public ReadOnlySpan<HostWorldWork> Worlds(int iteration) {
        ref readonly var sample = ref Samples[iteration];

        if (sample.WorldCount == 0) { return []; }
        if (m_readScratch.Length < sample.WorldCount) { m_readScratch = new HostWorldWork[sample.WorldCount]; }

        var span = m_worlds.GetSpan().Slice(start: sample.FirstWorld, length: sample.WorldCount);

        for (var i = 0; (i < span.Length); i++) {
            ref readonly var entry = ref span[i];

            m_readScratch[i] = new HostWorldWork(World: m_worldNames[entry.WorldId], Steps: entry.Steps, Ticks: entry.Ticks);
        }
        return m_readScratch.AsSpan(start: 0, length: sample.WorldCount);
    }

    /// <summary>Converts clock ticks to milliseconds.</summary>
    /// <param name="ticks">The ticks.</param>
    /// <returns>The milliseconds.</returns>
    public double Milliseconds(long ticks) => ((ticks * 1000.0) / Frequency);
    /// <summary>Converts named work's stopwatch ticks to milliseconds.</summary>
    public static double WorkMilliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
    /// <summary>Writes named parts as a JSON object of milliseconds, the form every report of frame-thread work shares.</summary>
    /// <param name="parts">The parts' stopwatch ticks.</param>
    /// <param name="first">The first part written.</param>
    /// <param name="end">The part after the last written.</param>
    /// <param name="total">The milliseconds the parts are read against, which adds an <c>other</c> member holding what
    /// no part names, or <see langword="null"/> to write the parts alone.</param>
    /// <param name="divisor">What each part is divided by, such as the ticks a window ran for a mean per tick.</param>
    /// <returns>The object, one member per part by its name.</returns>
    public static JsonObject DescribeParts(in HostFrameWorkTimes parts, HostFrameWorkPart first, HostFrameWorkPart end, double? total = null, double divisor = 1.0) {
        var result = new JsonObject();
        var remaining = total;

        for (var part = (int)first; part < (int)end; part++) {
            var milliseconds = (WorkMilliseconds(parts[part]) / divisor);

            result[((HostFrameWorkPart)part).ToString()] = milliseconds;
            remaining -= milliseconds;
        }
        if (remaining is { } other) { result["other"] = other; }

        return result;
    }
    /// <summary>Writes counts by cause as a JSON object, the form every report of produce's captures and preparations
    /// shares: one member per cause that counted any, by its spelling (<see cref="HostFrameWork.Spell"/>).</summary>
    /// <param name="counts">The counts.</param>
    /// <returns>The object.</returns>
    public static JsonObject DescribeCauses(in HostPrepareCounts counts) {
        var result = new JsonObject();

        for (var cause = 0; (cause < (int)HostPrepareCause.Count); cause++) {
            if (counts[cause] != 0) { result[HostFrameWork.Spell(cause: (HostPrepareCause)cause)] = counts[cause]; }
        }

        return result;
    }
    /// <summary>Appends, in cause order, each cause that counted any as its spelling and count, the one spelling every
    /// per-iteration reading of produce's captures and preparations shares.</summary>
    /// <param name="builder">The builder appended to.</param>
    /// <param name="counts">The counts.</param>
    /// <param name="separator">What goes between two causes.</param>
    /// <returns>Whether any cause was named.</returns>
    public static bool AppendCauses(System.Text.StringBuilder builder, in HostPrepareCounts counts, string separator) {
        ArgumentNullException.ThrowIfNull(argument: builder);

        var named = false;

        for (var cause = 0; (cause < (int)HostPrepareCause.Count); cause++) {
            if (counts[cause] == 0) { continue; }
            if (named) { builder.Append(value: separator); }
            builder.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{HostFrameWork.Spell(cause: (HostPrepareCause)cause)} {counts[cause]}");
            named = true;
        }

        return named;
    }
    /// <summary>The least a part takes in one iteration for <see cref="AppendNamedParts"/> to name it.</summary>
    public const double NamedPartMilliseconds = 0.5;
    /// <summary>Appends, in part order, each part of one iteration that took any time and at least
    /// <paramref name="least"/> as its lower-case name and milliseconds, the one spelling every per-iteration reading of
    /// frame-thread work shares: a slow iteration's line in host.frames names the parts of
    /// <see cref="NamedPartMilliseconds"/> or more, and a row of a benchmark's frames.csv every part, so its parts sum
    /// to the iteration's work as run.json's do.</summary>
    /// <param name="builder">The builder appended to.</param>
    /// <param name="parts">The iteration's parts, in stopwatch ticks.</param>
    /// <param name="separator">What goes between two named parts.</param>
    /// <param name="least">The least milliseconds a part is named at; zero names every part that took any time.</param>
    /// <param name="format">How a part's milliseconds are written.</param>
    /// <returns>Whether any part was named.</returns>
    public static bool AppendNamedParts(System.Text.StringBuilder builder, in HostFrameWorkTimes parts, string separator, double least = NamedPartMilliseconds, string format = "0.00") {
        ArgumentNullException.ThrowIfNull(argument: builder);

        var named = false;

        for (var part = 0; (part < (int)HostFrameWorkPart.Count); part++) {
            var milliseconds = WorkMilliseconds(ticks: parts[part]);

            if ((parts[part] <= 0) || (milliseconds < least)) { continue; }
            if (named) { builder.Append(value: separator); }
            builder.Append(value: ((HostFrameWorkPart)part).ToString().ToLowerInvariant()).Append(value: ' ').Append(value: milliseconds.ToString(format: format, provider: System.Globalization.CultureInfo.InvariantCulture));
            named = true;
        }

        return named;
    }
    /// <summary>Reads the statistics of a span of the recording.</summary>
    /// <param name="from">The first iteration.</param>
    /// <param name="to">The end of the span, exclusive.</param>
    /// <param name="budgetMilliseconds">The work past which an iteration is over.</param>
    /// <returns>The statistics; an empty span reads zeros.</returns>
    public HostFrameStatistics Statistics(int from, int to, double budgetMilliseconds) {
        from = Math.Clamp(value: from, min: 0, max: Count);
        to = Math.Clamp(value: to, min: from, max: Count);

        var count = (to - from);
        var intervals = new double[count];
        var works = new double[count];
        var intervalTotal = 0.0;
        var workTotal = 0.0;
        var squares = 0.0;
        var stepTotal = 0.0;
        var over = 0;
        var overTwice = 0;
        var over50 = 0;
        var over100 = 0;
        var worst = -1;
        var steps = 0L;
        var gen0 = 0;
        var gen1 = 0;
        var gen2 = 0;
        var pauseTotal = 0.0;
        var pauseLongest = 0.0;
        var allocated = 0L;
        var flagged = 0;
        var stall = 0.0;
        var longestStall = 0.0;

        for (var index = 0; (index < count); index++) {
            ref readonly var sample = ref m_samples[(from + index)];
            var interval = Milliseconds(ticks: sample.Interval);
            var work = Milliseconds(ticks: sample.Work);
            var pause = Milliseconds(ticks: sample.Pause);

            intervals[index] = interval;
            works[index] = work;
            intervalTotal += interval;
            workTotal += work;
            squares += (interval * interval);
            if (index > 0) { stepTotal += Math.Abs(value: (interval - intervals[(index - 1)])); }
            if ((worst < 0) || (interval > intervals[(worst - from)])) { worst = (from + index); }
            over += ((work > budgetMilliseconds) ? 1 : 0);
            overTwice += ((work > (2.0 * budgetMilliseconds)) ? 1 : 0);
            over50 += ((work > 50.0) ? 1 : 0);
            over100 += ((work > 100.0) ? 1 : 0);
            steps += sample.Steps;
            gen0 += sample.Gen0;
            gen1 += sample.Gen1;
            gen2 += sample.Gen2;
            pauseTotal += pause;
            pauseLongest = Math.Max(val1: pauseLongest, val2: pause);
            allocated += sample.Allocated;
            flagged += ((sample.Flags != 0) ? 1 : 0);
            stall = ((sample.Steps == 0) ? (stall + interval) : 0.0);
            longestStall = Math.Max(val1: longestStall, val2: stall);
        }

        var mean = ((count > 0) ? (intervalTotal / count) : 0.0);

        Array.Sort(array: intervals);
        Array.Sort(array: works);

        return new HostFrameStatistics(
            AllocatedPerFrame: ((count > 0) ? ((double)allocated / count) : 0.0),
            Collections: (gen0, gen1, gen2),
            Flagged: flagged,
            Frames: count,
            Interval: HostFrameDistribution.Of(sorted: intervals, total: intervalTotal),
            LongestStall: longestStall,
            Over: over,
            Over100: over100,
            Over50: over50,
            OverTwice: overTwice,
            PacingDeviation: ((count > 0) ? Math.Sqrt(d: Math.Max(val1: 0.0, val2: ((squares / count) - (mean * mean)))) : 0.0),
            PacingStep: ((count > 1) ? (stepTotal / (count - 1)) : 0.0),
            PauseLongest: pauseLongest,
            PauseTotal: pauseTotal,
            Seconds: (intervalTotal / 1000.0),
            Steps: steps,
            Work: HostFrameDistribution.Of(sorted: works, total: workTotal),
            WorstIndex: worst
        );
    }
}
