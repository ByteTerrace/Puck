using System.Diagnostics;

namespace Puck.Hosting;

/// <summary>
/// The process's recent history of the machine's CPU counters and its own CPU time, sampled every
/// <see cref="Interval"/> on a timer, so a reading whose window is known only when it prints (the last frames
/// <c>host.frames</c> describes, a bake that just finished) can still be stamped with the foreign load over exactly that
/// window (<see cref="LoadBetween"/>). It holds <see cref="Capacity"/> samples, about an hour; a window that opened
/// before the oldest one reads an unknown load. A sample is a system call and a counter read, well under a microsecond of
/// a core four times a second. Process-wide: one host owns it (<see cref="Start"/>), and every instrument in the process
/// reads it.
/// </summary>
public sealed class ReadingHistory : IDisposable {
    /// <summary>The time between samples.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(milliseconds: 250);
    /// <summary>The samples kept.</summary>
    public const int Capacity = 16384;

    private readonly record struct Sample(long Timestamp, ulong Idle, ulong Total, double Own);

    private static ReadingHistory? Instance;

    private readonly Sample[] m_samples = new Sample[Capacity];
    private readonly Lock m_gate = new();
    private readonly Timer m_timer;
    private long m_count;

    private ReadingHistory() {
        Take();
        m_timer = new Timer(callback: static state => ((ReadingHistory)state!).Take(), dueTime: Interval, period: Interval, state: this);
    }

    /// <summary>Gets the process's history, or <see langword="null"/> before a host started one.</summary>
    public static ReadingHistory? Current => Volatile.Read(location: ref Instance);

    /// <summary>Starts the process's history, or returns the one already running.</summary>
    /// <returns>The history.</returns>
    public static ReadingHistory Start() {
        if (Volatile.Read(location: ref Instance) is { } running) { return running; }

        var started = new ReadingHistory();

        if (Interlocked.CompareExchange(location1: ref Instance, value: started, comparand: null) is { } raced) {
            started.Dispose();

            return raced;
        }

        return started;
    }

    // Reads and records under the gate, so the ring stays in timestamp order when the timer and a reader sample at once.
    private Sample Take() {
        lock (m_gate) {
            var times = HostProcessorTime.CpuTimes();
            var sample = new Sample(Timestamp: Stopwatch.GetTimestamp(), Idle: (times?.Idle ?? 0), Total: (times?.Total ?? 0), Own: HostProcessorTime.OwnCpuSeconds());

            if (times is not null) {
                m_samples[(int)(m_count % Capacity)] = sample;
                m_count++;
            }

            return sample;
        }
    }

    /// <summary>Returns the foreign load from a <see cref="Stopwatch"/> timestamp to now: from the latest sample at or
    /// before <paramref name="from"/> to a sample taken now.</summary>
    /// <param name="from">The window's opening, as <see cref="Stopwatch.GetTimestamp"/> returned it.</param>
    /// <returns>The load, or <see cref="ForeignLoad.Unknown"/> when the history holds no sample that old.</returns>
    public ForeignLoad LoadBetween(long from) {
        var now = Take();
        Sample opening;

        lock (m_gate) {
            // Samples are taken in timestamp order, so the latest one at or before the opening is a binary search.
            var low = Math.Max(val1: 0, val2: (m_count - Capacity));
            var high = (m_count - 1);
            var found = -1L;

            while (low <= high) {
                var middle = (low + ((high - low) / 2));

                if (m_samples[(int)(middle % Capacity)].Timestamp <= from) {
                    found = middle;
                    low = (middle + 1);
                } else {
                    high = (middle - 1);
                }
            }
            if (found < 0) { return ForeignLoad.Unknown; }
            opening = m_samples[(int)(found % Capacity)];
        }

        return ForeignLoad.Between(
            after: (now.Idle, now.Total),
            before: (opening.Idle, opening.Total),
            ownCpuSeconds: (now.Own - opening.Own),
            wallSeconds: Stopwatch.GetElapsedTime(startingTimestamp: opening.Timestamp, endingTimestamp: now.Timestamp).TotalSeconds
        );
    }

    /// <summary>Stops sampling; the samples taken stay readable.</summary>
    public void Dispose() => m_timer.Dispose();
}
