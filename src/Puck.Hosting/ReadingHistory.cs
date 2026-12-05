using System.Diagnostics;

namespace Puck.Hosting;

/// <summary>
/// The process's recent history of every process's CPU time (<see cref="ProcessCpuSnapshot"/>), taken every
/// <see cref="SnapshotInterval"/> on a timer, so a reading whose window is known only when it prints (the last frames
/// <c>host.frames</c> describes, a bake that just finished) can still be stamped with the foreign load over that window
/// (<see cref="LoadBetween"/>) and name the programs that used the machine across it (<see cref="CompetitorsBetween"/>). A
/// window is read from the latest snapshot at or before its opening, so it spans up to one interval more than the
/// reading. It holds <see cref="SnapshotCapacity"/> snapshots; a window that opened before the oldest reads an unknown
/// load. Process-wide: one host owns it (<see cref="Start"/>), and every instrument in the process reads it.
/// </summary>
public sealed class ReadingHistory : IDisposable {
    /// <summary>The time between process snapshots. One walks the process list, a few milliseconds of a core.</summary>
    public static readonly TimeSpan SnapshotInterval = TimeSpan.FromSeconds(seconds: 5);
    /// <summary>The process snapshots kept, sixteen minutes.</summary>
    public const int SnapshotCapacity = 192;

    private static ReadingHistory? Instance;

    private readonly ProcessCpuSnapshot?[] m_snapshots = new ProcessCpuSnapshot?[SnapshotCapacity];
    private readonly Lock m_gate = new();
    private readonly Timer m_timer;
    private long m_snapshotCount;

    private ReadingHistory() {
        Snap();
        m_timer = new Timer(callback: static state => ((ReadingHistory)state!).Snap(), dueTime: SnapshotInterval, period: SnapshotInterval, state: this);
    }

    // Takes a snapshot outside the gate, since it walks the process list, and records it under the gate, so the ring stays
    // in timestamp order when the timer and a reader overlap.
    private void Snap() {
        var snapshot = ProcessCpuSnapshot.Take();

        lock (m_gate) {
            if ((m_snapshotCount > 0) && (m_snapshots[(int)((m_snapshotCount - 1) % SnapshotCapacity)] is { } latest) && (latest.Timestamp > snapshot.Timestamp)) { return; }
            m_snapshots[(int)(m_snapshotCount % SnapshotCapacity)] = snapshot;
            m_snapshotCount++;
        }
    }
    // The latest snapshot at or before a timestamp, or null when every kept one is later.
    private ProcessCpuSnapshot? Opening(long at) {
        ProcessCpuSnapshot? opening = null;

        lock (m_gate) {
            for (var index = Math.Max(val1: 0, val2: (m_snapshotCount - SnapshotCapacity)); (index < m_snapshotCount); index++) {
                if (m_snapshots[(int)(index % SnapshotCapacity)] is { } snapshot && (snapshot.Timestamp <= at)) { opening = snapshot; }
            }
        }
        return opening;
    }
    // The earliest snapshot at or after a timestamp, or null when every kept one is earlier.
    private ProcessCpuSnapshot? Closing(long at) {
        lock (m_gate) {
            for (var index = Math.Max(val1: 0, val2: (m_snapshotCount - SnapshotCapacity)); (index < m_snapshotCount); index++) {
                if (m_snapshots[(int)(index % SnapshotCapacity)] is { } snapshot && (snapshot.Timestamp >= at)) { return snapshot; }
            }
        }
        return null;
    }

    /// <summary>Names the programs other than this process that used most CPU from a <see cref="Stopwatch"/> timestamp to
    /// now: from the latest process snapshot at or before <paramref name="from"/> to one taken now.</summary>
    /// <param name="from">The window's opening, as <see cref="Stopwatch.GetTimestamp"/> returned it.</param>
    /// <returns>The programs, most first; empty when no snapshot is that old.</returns>
    public HostCompetitor[] CompetitorsBetween(long from) =>
        ((Opening(at: from) is { } opening) ? ProcessCpuSnapshot.Between(after: ProcessCpuSnapshot.Take(), before: opening) : []);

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

    /// <summary>Returns the foreign load over a window of <see cref="Stopwatch"/> timestamps: the CPU the processes other
    /// than this one used (<see cref="ForeignLoad.Of"/>) from the latest snapshot at or before <paramref name="from"/> to
    /// the earliest at or after <paramref name="to"/>, or to a snapshot taken now.</summary>
    /// <param name="from">The window's opening, as <see cref="Stopwatch.GetTimestamp"/> returned it.</param>
    /// <param name="to">The window's close, or <see langword="null"/> for now.</param>
    /// <returns>The load over a span covering the whole window, or <see cref="ForeignLoad.Unknown"/> when the history holds no
    /// snapshot that old.</returns>
    public ForeignLoad LoadBetween(long from, long? to = null) {
        if (Opening(at: from) is not { } opening) { return ForeignLoad.Unknown; }

        var closing = (((to is { } close) ? Closing(at: close) : null) ?? ProcessCpuSnapshot.Take());

        return ForeignLoad.Of(
            othersCpuSeconds: ProcessCpuSnapshot.CpuSecondsBetween(after: closing, before: opening),
            wallSeconds: Stopwatch.GetElapsedTime(startingTimestamp: opening.Timestamp, endingTimestamp: closing.Timestamp).TotalSeconds
        );
    }

    /// <summary>Stops sampling; the snapshots taken stay readable.</summary>
    public void Dispose() => m_timer.Dispose();
}
