using System.Diagnostics;

namespace Puck.Hosting;

/// <summary>
/// The process's recent history of the machine's CPU counters and its own CPU time, sampled every
/// <see cref="Interval"/> on a timer, so a reading whose window is known only when it prints (the last frames
/// <c>host.frames</c> describes, a bake that just finished) can still be stamped with the foreign load over exactly that
/// window (<see cref="LoadBetween"/>). It holds <see cref="Capacity"/> samples, about an hour; a window that opened
/// before the oldest one reads an unknown load. A sample is a system call and a counter read, well under a microsecond of
/// a core four times a second. Every <see cref="SnapshotInterval"/> it also keeps a snapshot of every process's CPU time
/// (<see cref="ProcessCpuSnapshot"/>), so a stamp that refuses a window can name the programs that used the machine across
/// it (<see cref="CompetitorsBetween"/>). Process-wide: one host owns it (<see cref="Start"/>), and every instrument in the
/// process reads it.
/// </summary>
public sealed class ReadingHistory : IDisposable {
    /// <summary>The time between samples.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(milliseconds: 250);
    /// <summary>The samples kept.</summary>
    public const int Capacity = 16384;
    /// <summary>The time between process snapshots: coarse, since one walks the process list.</summary>
    public static readonly TimeSpan SnapshotInterval = TimeSpan.FromSeconds(seconds: 15);
    /// <summary>The process snapshots kept, about sixteen minutes; a window that opened before the oldest names no program.</summary>
    public const int SnapshotCapacity = 64;

    private readonly record struct Sample(long Timestamp, ulong Idle, ulong Total, double Own);

    private static ReadingHistory? Instance;

    private readonly Sample[] m_samples = new Sample[Capacity];
    private readonly ProcessCpuSnapshot?[] m_snapshots = new ProcessCpuSnapshot?[SnapshotCapacity];
    private readonly Lock m_gate = new();
    private readonly Timer m_timer;
    private long m_count;
    private long m_ticks;
    private long m_snapshotCount;

    private ReadingHistory() {
        Take();
        Snap();
        m_timer = new Timer(callback: static state => ((ReadingHistory)state!).Tick(), dueTime: Interval, period: Interval, state: this);
    }

    // The timer's sample, and every SnapshotInterval a process snapshot, taken outside the gate since it walks the process
    // list.
    private void Tick() {
        _ = Take();
        // A timer's callbacks may overlap when one runs long, so the count is taken atomically.
        if ((Interlocked.Increment(location: ref m_ticks) % ((long)(SnapshotInterval / Interval))) == 0) { Snap(); }
    }
    private void Snap() {
        var snapshot = ProcessCpuSnapshot.Take();

        lock (m_gate) {
            m_snapshots[(int)(m_snapshotCount % SnapshotCapacity)] = snapshot;
            m_snapshotCount++;
        }
    }

    /// <summary>Names the programs other than this process that used most CPU from a <see cref="Stopwatch"/> timestamp to
    /// now: from the latest process snapshot at or before <paramref name="from"/> to one taken now.</summary>
    /// <param name="from">The window's opening, as <see cref="Stopwatch.GetTimestamp"/> returned it.</param>
    /// <returns>The programs, most first; empty when no snapshot is that old.</returns>
    public HostCompetitor[] CompetitorsBetween(long from) {
        ProcessCpuSnapshot? opening = null;

        lock (m_gate) {
            for (var index = Math.Max(val1: 0, val2: (m_snapshotCount - SnapshotCapacity)); (index < m_snapshotCount); index++) {
                if (m_snapshots[(int)(index % SnapshotCapacity)] is { } snapshot && (snapshot.Timestamp <= from)) { opening = snapshot; }
            }
        }

        return ((opening is null) ? [] : ProcessCpuSnapshot.Between(after: ProcessCpuSnapshot.Take(), before: opening));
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

    /// <summary>Returns the foreign load over a window of <see cref="Stopwatch"/> timestamps: from the latest sample at or
    /// before <paramref name="from"/> to the earliest at or after <paramref name="to"/>, or to a sample taken now.</summary>
    /// <param name="from">The window's opening, as <see cref="Stopwatch.GetTimestamp"/> returned it.</param>
    /// <param name="to">The window's close, or <see langword="null"/> for now.</param>
    /// <returns>The load over a span covering the whole window, or <see cref="ForeignLoad.Unknown"/> when the history holds no
    /// sample that old.</returns>
    public ForeignLoad LoadBetween(long from, long? to = null) {
        var now = Take();
        Sample opening;
        var closing = now;

        lock (m_gate) {
            // Samples are taken in timestamp order, so the latest one at or before a timestamp is a binary search.
            var found = Latest(at: from);

            if (found < 0) { return ForeignLoad.Unknown; }
            opening = m_samples[(int)(found % Capacity)];
            if ((to is { } close) && ((Latest(at: close) + 1L) is var after) && (after < m_count)) {
                closing = m_samples[(int)(after % Capacity)];
            }
        }

        return ForeignLoad.Between(
            after: (closing.Idle, closing.Total),
            before: (opening.Idle, opening.Total),
            ownCpuSeconds: (closing.Own - opening.Own),
            wallSeconds: Stopwatch.GetElapsedTime(startingTimestamp: opening.Timestamp, endingTimestamp: closing.Timestamp).TotalSeconds
        );
    }
    // The index of the latest kept sample at or before a timestamp, or -1 when every kept sample is later; called under the
    // gate.
    private long Latest(long at) {
        var low = Math.Max(val1: 0, val2: (m_count - Capacity));
        var high = (m_count - 1);
        var found = -1L;

        while (low <= high) {
            var middle = (low + ((high - low) / 2));

            if (m_samples[(int)(middle % Capacity)].Timestamp <= at) {
                found = middle;
                low = (middle + 1);
            } else {
                high = (middle - 1);
            }
        }
        return found;
    }

    /// <summary>Stops sampling; the samples taken stay readable.</summary>
    public void Dispose() => m_timer.Dispose();
}
