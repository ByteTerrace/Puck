namespace Puck.Cli.Host;

/// <summary>
/// Learns which tracked starts and lease holds have gone idle, and records it machine-wide (<see cref="StartIdleness"/>). A
/// process that used under <see cref="BusyCpuSeconds"/> of CPU over a <see cref="Plateau"/> is not running the work it holds
/// the machine for (a hung test run, a World nobody drives), so every process's admission stops waiting on it for the device
/// or the heavy lease and a quiet window stops waiting for its heavy test run. A hold is observed as its holder's whole process
/// tree, by the CPU time the tree has used.
/// <para>Each reading's starts and holds come from the processes the probe lists (<see cref="HostSample.Starts"/>,
/// <see cref="HostSample.Holds"/>). The observer that sees a process stay quiet for a plateau writes the mark, and any
/// observer that sees it use CPU again removes it, so the mark follows the process whichever CLI is watching. A mark another
/// observer wrote counts until this one sees the process use CPU itself. A tree's CPU time falls when a busy child exits; the
/// anchor follows it down without counting the fall as use, so the next child's work is measured from there. A process whose
/// CPU time cannot be read is never idle.</para>
/// </summary>
public sealed class HostIdleness {
    /// <summary>Without CPU use for this long a tracked process is idle.</summary>
    public static readonly TimeSpan Plateau = TimeSpan.FromMinutes(1);
    /// <summary>The CPU time, in seconds, a process uses to count as busy: under it for a <see cref="Plateau"/> a process is
    /// idle. A hung process still wakes for a timer or a collection now and then, which this tolerates.</summary>
    public const double BusyCpuSeconds = 1.0;

    // CpuAnchor is the process's CPU time when BusyAt was last set; FirstAt is when it was first seen.
    private sealed record Watch(double CpuAnchor, long BusyAt, long FirstAt);

    private readonly Lock m_gate = new();
    // Keyed by process id and start ticks: a recycled id is another process, and carries none of the last one's history.
    private readonly Dictionary<(int Id, long StartTicks), Watch> m_starts = [];
    private readonly Dictionary<(int Id, long StartTicks), Watch> m_holds = [];

    /// <summary>Gets the observer of this process, which every admission of a real machine reading feeds, so a wait that
    /// builds a fresh probe each time still keeps what it has seen of a process.</summary>
    public static HostIdleness Session { get; } = new();

    /// <summary>Folds one reading's starts and holds into what has been seen of them, marks those that have gone idle and
    /// clears the marks of those that have used CPU again.</summary>
    /// <param name="root">The shared lease directory the marks live in.</param>
    /// <param name="reading">The machine reading.</param>
    /// <param name="clock">The clock the plateau is measured on.</param>
    public void Observe(string root, HostSample reading, TimeProvider clock) {
        lock (m_gate) {
            Fold(clock: clock, root: root, seen: m_starts, processes: (reading.Starts ?? []).Select(static start => (start.Id, start.StartTicks, start.Kind, start.CpuSeconds, start.IdleSince)));
            Fold(clock: clock, root: root, seen: m_holds, processes: (reading.Holds ?? []).Select(static hold => (hold.Id, hold.StartTicks, hold.Kind, hold.CpuSeconds, hold.IdleSince)));
        }
    }
    private static void Fold(string root, TimeProvider clock, Dictionary<(int Id, long StartTicks), Watch> seen, IEnumerable<(int Id, long StartTicks, HostStartKind Kind, double CpuSeconds, DateTimeOffset? IdleSince)> processes) {
        var live = new HashSet<(int Id, long StartTicks)>();

        foreach (var (id, startTicks, kind, cpuSeconds, markedSince) in processes) {
            var key = (id, startTicks);
            var now = clock.GetTimestamp();
            var watch = seen.GetValueOrDefault(key: key) ?? new Watch(CpuAnchor: cpuSeconds, BusyAt: now, FirstAt: now);
            var busy = (!double.IsFinite(d: cpuSeconds) || !double.IsFinite(d: watch.CpuAnchor) || (cpuSeconds >= (watch.CpuAnchor + BusyCpuSeconds)));

            watch = watch with {
                BusyAt = (busy ? now : watch.BusyAt),
                CpuAnchor = ((double.IsFinite(d: cpuSeconds) && (busy || (cpuSeconds < watch.CpuAnchor))) ? cpuSeconds : watch.CpuAnchor),
            };
            seen[key] = watch;
            _ = live.Add(item: key);

            // Another observer's mark counts until this one sees the process use CPU itself.
            var quiet = (clock.GetElapsedTime(startingTimestamp: watch.BusyAt) >= Plateau) || ((markedSince is not null) && (watch.BusyAt == watch.FirstAt));

            if (busy && (markedSince is not null)) { StartIdleness.Clear(root: root, processId: id, startTicks: startTicks); }
            else if (quiet && (markedSince is null)) { StartIdleness.Mark(root: root, start: new IdleStart(Kind: kind, ProcessId: id, Since: (clock.GetUtcNow() - clock.GetElapsedTime(startingTimestamp: watch.BusyAt)), StartTicks: startTicks)); }
        }
        foreach (var gone in seen.Keys.Where(predicate: key => !live.Contains(item: key)).ToArray()) { _ = seen.Remove(key: gone); }
    }
}
