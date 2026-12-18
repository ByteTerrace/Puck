using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Puck.Abstractions.Memory;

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
public sealed partial class ProcessCpuSnapshot {
    private const uint SystemProcessInformation = 5;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int MaxCachedProcessNames = 2048;

    private static readonly Lock WindowsSnapshotLock = new();
    private static readonly OwnedBuffer<byte> WindowsSnapshotBuffer = new(allocator: null, capacity: (256 * 1024));
    private static readonly Dictionary<string, string> WindowsProcessNames = new(comparer: StringComparer.Ordinal);

    [LibraryImport(libraryName: "ntdll.dll")]
    private static unsafe partial int NtQuerySystemInformation(uint systemInformationClass, void* systemInformation, uint systemInformationLength, out uint returnLength);

    private readonly Dictionary<(int Id, long Started), (string Name, double CpuSeconds)> m_processes;
    private readonly long m_latestStart;

    private ProcessCpuSnapshot(long timestamp, Dictionary<(int Id, long Started), (string Name, double CpuSeconds)> processes, long latestStart) {
        Timestamp = timestamp;
        m_processes = processes;
        m_latestStart = latestStart;
    }

    /// <summary>Gets the <see cref="Stopwatch"/> timestamp the snapshot was taken at.</summary>
    public long Timestamp { get; }
    /// <summary>Gets how many processes the snapshot read.</summary>
    public int Count => m_processes.Count;

    /// <summary>Takes a snapshot of every process this process may read, except this process itself.</summary>
    /// <returns>The snapshot; a process the system will not let this one read is left out.</returns>
    public static ProcessCpuSnapshot Take() {
        if (OperatingSystem.IsLinux()) {
            var snapshot = new Dictionary<(int Id, long Started), (string Name, double CpuSeconds)>();
            var latest = long.MinValue;

            // Each process directory's id, parsed from its name without building its path.
            var ids = new System.IO.Enumeration.FileSystemEnumerable<int>(
                directory: "/proc",
                transform: static (ref entry) => (int.TryParse(s: entry.FileName, style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var parsed) ? parsed : 0)
            ) { ShouldIncludePredicate = static (ref entry) => entry.IsDirectory };

            foreach (var id in ids) {
                if ((id <= 0) || (id == Environment.ProcessId)) { continue; }
                try {
                    var stat = ProcessInspection.LinuxStat(includeName: true, processId: id);

                    snapshot[(id, stat.Started)] = (stat.Name!, stat.CpuSeconds);
                    if (stat.Started > latest) { latest = stat.Started; }
                } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or FormatException or OverflowException)) { }
            }
            return new ProcessCpuSnapshot(processes: snapshot, timestamp: Stopwatch.GetTimestamp(), latestStart: latest);
        }
        if (OperatingSystem.IsWindows() && (IntPtr.Size == 8)) {
            return TakeWindows();
        }

        var processes = Process.GetProcesses();
        var table = new Dictionary<(int Id, long Started), (string Name, double CpuSeconds)>(capacity: processes.Length);
        var self = Environment.ProcessId;
        var latestStart = long.MinValue;

        try {
            foreach (var process in processes) {
                if (process.Id == self) { continue; }
                try {
                    var cpu = HostProcessorTime.CpuSeconds(process: process);

                    if (double.IsFinite(d: cpu)) {
                        var started = ProcessInspection.StartTicks(process: process);

                        table[(process.Id, started)] = (process.ProcessName, cpu);
                        if (started > latestStart) { latestStart = started; }
                    }
                } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)) { }
            }
        } finally {
            foreach (var process in processes) { process.Dispose(); }
        }

        return new ProcessCpuSnapshot(processes: table, timestamp: Stopwatch.GetTimestamp(), latestStart: latestStart);
    }

    private static unsafe ProcessCpuSnapshot TakeWindows() {
        var self = Environment.ProcessId;
        var table = new Dictionary<(int Id, long Started), (string Name, double CpuSeconds)>(capacity: 256);
        var latestStart = long.MinValue;

        lock (WindowsSnapshotLock) {
            if (WindowsSnapshotBuffer.Length == 0) {
                WindowsSnapshotBuffer.Resize(clear: false, length: (256 * 1024), preserve: false);
            }

            var status = StatusInfoLengthMismatch;

            for (var attempt = 0; (attempt < 4); attempt++) {
                uint returned;

                using (var pinned = WindowsSnapshotBuffer.Pin()) {
                    status = NtQuerySystemInformation(
                        systemInformationClass: SystemProcessInformation,
                        systemInformation: pinned.Pointer,
                        systemInformationLength: ((uint)WindowsSnapshotBuffer.Length),
                        returnLength: out returned
                    );
                }
                if (status != StatusInfoLengthMismatch) {
                    break;
                }

                var nextCapacity = Math.Max(val1: checked((WindowsSnapshotBuffer.Length * 2)), val2: checked((((int)returned) + (64 * 1024))));

                WindowsSnapshotBuffer.Resize(clear: false, length: nextCapacity, preserve: false);
            }

            if (status == 0) {
                var span = WindowsSnapshotBuffer.GetSpan();
                var lookup = WindowsProcessNames.GetAlternateLookup<ReadOnlySpan<char>>();

                fixed (byte* start = span) {
                    var offset = 0;
                    var limit = span.Length;

                    while ((offset + 0x58) <= limit) {
                        var entry = (start + offset);
                        var nextOffset = *((uint*)entry);
                        var pid = ((int)(*((nint*)(entry + 0x50))));
                        var createTime = *((long*)(entry + 0x20));

                        if ((pid > 0) && (pid != self) && (createTime > 0L)) {
                            var imageLengthBytes = *((ushort*)(entry + 0x38));
                            var imageBuffer = *((char**)(entry + 0x40));

                            if ((imageBuffer is not null) && (imageLengthBytes >= sizeof(char))) {
                                var chars = new ReadOnlySpan<char>(length: (imageLengthBytes / sizeof(char)), pointer: imageBuffer);

                                if (chars.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".exe")) {
                                    chars = chars[..^4];
                                }

                                if (!lookup.TryGetValue(key: chars, value: out var name)) {
                                    name = new string(value: chars);
                                    if (WindowsProcessNames.Count < MaxCachedProcessNames) {
                                        WindowsProcessNames[name] = name;
                                    }
                                }

                                var userTime = *((long*)(entry + 0x28));
                                var kernelTime = *((long*)(entry + 0x30));
                                var started = DateTime.FromFileTimeUtc(fileTime: createTime).Ticks;
                                var cpu = ((kernelTime + userTime) / HostProcessorTime.TicksPerSecond);

                                if (double.IsFinite(d: cpu)) {
                                    table[(pid, started)] = (name, cpu);
                                    if (started > latestStart) {
                                        latestStart = started;
                                    }
                                }
                            }
                        }

                        if (nextOffset == 0u) {
                            break;
                        }
                        offset += ((int)nextOffset);
                    }
                }
            }
        }

        return new ProcessCpuSnapshot(processes: table, timestamp: Stopwatch.GetTimestamp(), latestStart: latestStart);
    }

    /// <summary>Looks up a process recorded in this snapshot by its identifier and start ticks.</summary>
    /// <param name="processId">The process identifier.</param>
    /// <param name="startTicks">The process start ticks returned by <see cref="ProcessInspection.StartTicks(int)"/>.</param>
    /// <param name="name">The process name recorded in the snapshot.</param>
    /// <param name="cpuSeconds">The process CPU seconds recorded in the snapshot.</param>
    /// <returns><see langword="true"/> when the snapshot holds that process instance.</returns>
    public bool TryGetProcess(int processId, long startTicks, out string name, out double cpuSeconds) {
        if (m_processes.TryGetValue(key: (processId, startTicks), value: out var entry)) {
            name = entry.Name;
            cpuSeconds = entry.CpuSeconds;
            return true;
        }
        name = string.Empty;
        cpuSeconds = 0.0;
        return false;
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
            (before.m_processes.TryGetValue(key: entry.Key, value: out var opening)
                ? Math.Max(val1: 0.0, val2: (entry.Value.CpuSeconds - opening.CpuSeconds))
                : ((entry.Key.Started > before.m_latestStart) ? entry.Value.CpuSeconds : 0.0))));
}
