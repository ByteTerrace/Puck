using System.Diagnostics;
using System.Globalization;

namespace Puck.Hosting;

/// <summary>One program's share of the CPU other processes used in a window.</summary>
/// <param name="Name">The process name, without extension; every process of that name is one entry.</param>
/// <param name="Processes">How many processes of the name used CPU in the window.</param>
/// <param name="CpuSeconds">The CPU seconds they used in it.</param>
public sealed record HostCompetitor(string Name, int Processes, double CpuSeconds) {
    /// <summary>How many programs a report names.</summary>
    public const int TopCount = 5;

    /// <summary>Groups per-process CPU use by program name and ranks the programs that used most, most first: the one
    /// ranking the CLI's competition recorder and a World's in-process stamp share.</summary>
    /// <param name="uses">Each process's name and the CPU seconds it used in the window; processes that used none are
    /// left out.</param>
    /// <param name="count">The most programs to return.</param>
    /// <returns>The programs, most first.</returns>
    public static HostCompetitor[] Rank(IEnumerable<(string Name, double CpuSeconds)> uses, int count = TopCount) =>
        [.. uses.Where(predicate: static use => (use.CpuSeconds > 0.0))
            .GroupBy(keySelector: static use => use.Name, comparer: StringComparer.OrdinalIgnoreCase)
            .Select(selector: static group => new HostCompetitor(Name: group.Key, Processes: group.Count(), CpuSeconds: group.Sum(selector: static use => use.CpuSeconds)))
            .OrderByDescending(keySelector: static competitor => competitor.CpuSeconds)
            .Take(count: count)];
    /// <summary>Spells a list of programs: <c>MsMpEng x1 4.2 s, steam x3 2.0 s</c>, or <c>no named process</c>.</summary>
    /// <param name="competitors">The programs, most first.</param>
    /// <returns>The spelling.</returns>
    public static string Spell(IReadOnlyList<HostCompetitor> competitors) =>
        ((competitors.Count == 0) ? "no named process" : string.Join(separator: ", ", values: competitors.Select(selector: static competitor => competitor.ToString())));
    /// <summary>Returns the program's spelling: its name, process count and CPU seconds.</summary>
    /// <returns>The spelling.</returns>
    public override string ToString() => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Name} x{Processes} {CpuSeconds:0.0} s");
}

/// <summary>
/// Every process's CPU time at one moment, keyed by process id and start ticks so a recycled id never joins another
/// process's time. Two snapshots name who used the machine between them (<see cref="Between"/>). Taking one walks the
/// process list, a few milliseconds of one core, so a caller takes them coarsely: <see cref="ReadingHistory"/> every
/// <see cref="ReadingHistory.SnapshotInterval"/>, and a stamp once more when it refuses a window.
/// </summary>
public sealed class ProcessCpuSnapshot {
    private readonly Dictionary<(int Id, long Started), (string Name, double CpuSeconds)> m_processes;
    private readonly long m_latestStart;

    private ProcessCpuSnapshot(long timestamp, Dictionary<(int Id, long Started), (string Name, double CpuSeconds)> processes) {
        Timestamp = timestamp;
        m_processes = processes;
        m_latestStart = ((processes.Count == 0) ? long.MinValue : processes.Keys.Max(selector: static key => key.Started));
    }

    /// <summary>Gets the <see cref="Stopwatch"/> timestamp the snapshot was taken at.</summary>
    public long Timestamp { get; }

    /// <summary>Takes a snapshot of every process this process may read, except this process itself.</summary>
    /// <returns>The snapshot; a process the system will not let this one read is left out.</returns>
    public static ProcessCpuSnapshot Take() {
        if (OperatingSystem.IsLinux()) {
            var snapshot = new Dictionary<(int Id, long Started), (string Name, double CpuSeconds)>();

            foreach (var directory in Directory.EnumerateDirectories(path: "/proc")) {
                if (!int.TryParse(s: Path.GetFileName(path: directory.AsSpan()), style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var id) || (id == Environment.ProcessId)) { continue; }
                try {
                    var stat = ProcessInspection.LinuxStat(processId: id, includeName: true);

                    snapshot[(id, stat.Started)] = (stat.Name!, stat.CpuSeconds);
                } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or OverflowException) { }
            }
            return new ProcessCpuSnapshot(processes: snapshot, timestamp: Stopwatch.GetTimestamp());
        }

        var processes = Process.GetProcesses();
        var table = new Dictionary<(int Id, long Started), (string Name, double CpuSeconds)>(capacity: processes.Length);
        var self = Environment.ProcessId;

        try {
            foreach (var process in processes) {
                if (process.Id == self) { continue; }
                try {
                    var cpu = HostProcessorTime.CpuSeconds(process: process);

                    if (double.IsFinite(d: cpu)) { table[(process.Id, ProcessInspection.StartTicks(process: process))] = (process.ProcessName, cpu); }
                } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)) { }
            }
        } finally {
            foreach (var process in processes) { process.Dispose(); }
        }

        return new ProcessCpuSnapshot(processes: table, timestamp: Stopwatch.GetTimestamp());
    }

    /// <summary>Names the programs that used most CPU between two snapshots of the same machine. A process in both counts
    /// what it used between them; one only in the later that started after every process the earlier saw began inside the
    /// window and counts all its time; any other process only in the later is left out, since its time before the window is
    /// unknown. Start ticks compare within one clock domain (<see cref="ProcessInspection.StartTicks(int)"/>), so this holds on
    /// every platform.</summary>
    /// <param name="before">The snapshot at the window's opening.</param>
    /// <param name="after">The snapshot at its close.</param>
    /// <param name="count">The most programs to return.</param>
    /// <returns>The programs, most first.</returns>
    public static HostCompetitor[] Between(ProcessCpuSnapshot before, ProcessCpuSnapshot after, int count = HostCompetitor.TopCount) =>
        HostCompetitor.Rank(count: count, uses: Uses(after: after, before: before));
    /// <summary>Returns the CPU seconds every process other than this one used between two snapshots of the same machine,
    /// counted as <see cref="Between"/> counts them. Kernel time no process owns is not in it.</summary>
    /// <param name="before">The snapshot at the window's opening.</param>
    /// <param name="after">The snapshot at its close.</param>
    /// <returns>The CPU seconds.</returns>
    public static double CpuSecondsBetween(ProcessCpuSnapshot before, ProcessCpuSnapshot after) =>
        Uses(after: after, before: before).Sum(selector: static use => use.CpuSeconds);
    private static IEnumerable<(string Name, double CpuSeconds)> Uses(ProcessCpuSnapshot before, ProcessCpuSnapshot after) =>
        after.m_processes.Select(selector: entry => (entry.Value.Name,
            before.m_processes.TryGetValue(key: entry.Key, value: out var opening)
                ? Math.Max(val1: 0.0, val2: (entry.Value.CpuSeconds - opening.CpuSeconds))
                : ((entry.Key.Started > before.m_latestStart) ? entry.Value.CpuSeconds : 0.0)));
}
