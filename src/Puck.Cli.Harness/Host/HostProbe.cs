using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using Puck.Hosting;

namespace Puck.Cli.Host;

/// <summary>
/// Reads the machine for <see cref="HostLoadMonitor"/>: CPU busy time since the previous reading, free physical memory,
/// free disk on the checkout's drive, and the running processes <see cref="HostProcesses"/> classifies, with each tracked
/// start's CPU time. It uses only cheap operating-system queries (kernel time counters, the memory status, the process list,
/// each process's command line and a tracked start's CPU time) and never starts a process, so running it is never itself
/// heavy or GPU work. Windows reads through kernel32 and ntdll; Linux through <c>/proc</c>. Every reading also feeds
/// <see cref="HostIdleness.Session"/>, which marks the starts that have gone idle.
/// </summary>
/// <param name="checkoutRoot">The checkout whose drive's free disk is read.</param>
public sealed partial class HostProbe(string checkoutRoot) {
    private readonly HostGpuMeter m_gpu = new();
    private (ulong Idle, ulong Total)? m_previous;
    private string? m_leaseRoot;
    private bool m_leaseRootRead;

    /// <summary>Gets this probe's checkout's shared lease root, or null when it has none.</summary>
    public string? LeaseRoot {
        get {
            if (!m_leaseRootRead) {
                m_leaseRootRead = true;
                try { m_leaseRoot = CliLease.RootAsync(checkout: checkoutRoot).GetAwaiter().GetResult(); } catch (InvalidOperationException) { }
            }
            return m_leaseRoot;
        }
    }
    // The starts other observers found idle (StartIdleness) among the running processes, from the checkout's shared lease
    // directory; none when the checkout names no such directory.
    private IReadOnlyDictionary<(int ProcessId, long StartTicks), IdleStart> IdleMarks(Dictionary<int, (int Parent, DateTime Started)> tree) {
        if (LeaseRoot is not { } root) { return new Dictionary<(int, long), IdleStart>(); }

        try {
            var running = tree.Where(predicate: static entry => (entry.Value.Started != DateTime.MinValue)).ToDictionary(keySelector: static entry => entry.Key, elementSelector: static entry => entry.Value.Started.ToUniversalTime().Ticks);

            return StartIdleness.Among(root: root, running: running);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return new Dictionary<(int, long), IdleStart>();
        }
    }

    // The holds other processes were admitted to, each with its holder's process tree's CPU time measured. A hold of this
    // process or of one of its ancestors is left out (HostSample.Holds), and so is one whose holder runs inside another counted
    // hold's tree, which already covers it. Only the processes of a hold's tree pay the handle their CPU time is read through.
    private List<HostLeaseHold> Holds(Dictionary<int, (int Parent, DateTime Started)> tree, int self, IReadOnlyDictionary<(int ProcessId, long StartTicks), IdleStart> idle) {
        List<HostLeaseHold> holds = [];

        if (LeaseRoot is not { } root) { return holds; }

        IReadOnlyList<CliLease.AdmittedHold> admitted;

        try {
            admitted = CliLease.AdmittedHolds(now: DateTimeOffset.UtcNow, root: root);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return holds;
        }

        foreach (var hold in admitted) {
            if ((hold.ProcessId == self) || !tree.TryGetValue(key: hold.ProcessId, value: out var entry) || (entry.Started.ToUniversalTime().Ticks != hold.StartTicks) || ProcessInspection.IsAncestor(pid: hold.ProcessId, ticks: hold.StartTicks)) { continue; }

            int[] members = [hold.ProcessId, .. HostProcesses.Descendants(processes: tree, root: hold.ProcessId)];
            double cpuSeconds = 0;
            var timed = false;

            foreach (var member in members) {
                try {
                    using var process = Process.GetProcessById(processId: member);

                    if (HostProcessorTime.CpuSeconds(process: process) is var seconds && double.IsFinite(d: seconds)) {
                        cpuSeconds += seconds;
                        timed = true;
                    }
                } catch (ArgumentException) { }
            }
            holds.Add(item: new HostLeaseHold(CpuSeconds: (timed ? cpuSeconds : double.NaN), Device: hold.Device, Holder: hold.Holder, Id: hold.ProcessId, IdleSince: (idle.TryGetValue(key: (hold.ProcessId, hold.StartTicks), value: out var idleStart) ? idleStart.Since : null), Kind: hold.Kind, Lease: hold.Lease, Members: members, StartTicks: hold.StartTicks));
        }

        return [.. holds.Where(predicate: hold => !holds.Any(predicate: other => (other.Id != hold.Id) && other.Members.Contains(value: hold.Id)))];
    }
    /// <summary>Reads when a process started.</summary>
    /// <param name="process">The process.</param>
    /// <returns>The start as a UTC instant whose ticks are <see cref="ProcessInspection.StartTicks(Process)"/>, the identity every lease holder
    /// and mark records (on Linux a count since boot, so only for ordering and identity), or <see cref="DateTime.MinValue"/> when
    /// the platform will not say.</returns>
    public static DateTime StartOf(Process process) {
        try {
            return new DateTime(ticks: ProcessInspection.StartTicks(process: process), kind: DateTimeKind.Utc);
        } catch (Exception exception) when ((exception is Win32Exception or InvalidOperationException or NotSupportedException or ArgumentException)) {
            return DateTime.MinValue;
        }
    }
    private static double FreeRamGb() =>
        ((Puck.Hosting.HostMemory.AvailablePhysicalBytes() is { } available) ? (available / 1073741824.0) : double.NaN);

    /// <summary>Computes CPU busy percentage from two counter readings, or NaN when the interval is unusable.</summary>
    /// <param name="before">The previous idle and total counters.</param>
    /// <param name="after">The current idle and total counters.</param>
    /// <returns>The interval's busy percentage.</returns>
    public static double CpuPercent((ulong Idle, ulong Total)? before, (ulong Idle, ulong Total)? after) =>
        (((before is { } previous) && (after is { } current) && (current.Total > previous.Total) &&
            (current.Idle >= previous.Idle) && ((current.Idle - previous.Idle) <= (current.Total - previous.Total)))
            ? (100.0 * (1.0 - ((current.Idle - previous.Idle) / ((double)(current.Total - previous.Total)))))
            : double.NaN);
    /// <summary>Queries the filesystem's available bytes and converts them to gigabytes.</summary>
    /// <param name="directory">The working directory.</param>
    /// <param name="availableBytes">The operating-system query.</param>
    /// <returns>The available gigabytes.</returns>
    public static double FreeDiskGb(string directory, Func<string, ulong> availableBytes) =>
        (availableBytes(arg: directory) / 1073741824.0);

    private static ulong AvailableDiskBytes(string directory) =>
        ((Puck.Hosting.HostVolume.Read(directory: directory) is { } volume)
            ? ((ulong)volume.AvailableBytes)
            : throw new IOException(message: $"The volume holding '{directory}' could not be read."));

    /// <summary>Takes one reading. The CPU figure covers the time since the previous reading; the first reading waits
    /// <paramref name="firstInterval"/> to have an interval at all.</summary>
    /// <param name="firstInterval">How long the first reading measures CPU over.</param>
    /// <param name="includeIdleDevice">Read dedicated memory even without a GPU holder for a load report.
    /// Admission only needs the reading beside another holder.</param>
    /// <returns>The reading.</returns>
    public HostSample Sample(TimeSpan firstInterval, bool includeIdleDevice = false) {
        if (m_previous is null) {
            m_previous = HostProcessorTime.CpuTimes();
            Thread.Sleep(timeout: firstInterval);
        }

        var times = HostProcessorTime.CpuTimes();
        var cpu = CpuPercent(after: times, before: m_previous);

        m_previous = times;

        string? holder = null;
        string? heavy = null;
        var reuse = 0;
        var self = Environment.ProcessId;
        var running = new List<(int Id, string Name, string CommandLine, HostStartKind? Kind, double CpuSeconds)>();
        var tree = new Dictionary<int, (int Parent, DateTime Started)>();

        foreach (var process in Process.GetProcesses()) {
            using (process) {
                var started = StartOf(process: process);

                tree[process.Id] = (ProcessInspection.ParentId(processId: process.Id), started);

                // The probe never matches itself, whatever its own command line says.
                if (process.Id != self) {
                    var name = process.ProcessName;
                    var commandLine = ProcessInspection.CommandLine(processId: process.Id);
                    var kind = HostProcesses.RunningStart(commandLine: commandLine, name: name);

                    // Only a tracked start pays the handle its CPU time is read through.
                    running.Add(item: (process.Id, name, commandLine, kind, ((kind is null) ? double.NaN : HostProcessorTime.CpuSeconds(process: process))));
                }
            }
        }

        // A heavy test run or a device World this process started is its own work, never another's hold on the machine:
        // a process that starts several device Worlds holds the GPU lease for all of them.
        var own = HostProcesses.Descendants(processes: tree, root: self);

        List<HostRunningStart> starts = [];
        var idle = IdleMarks(tree: tree);

        foreach (var (id, name, commandLine, tracked, cpuSeconds) in running) {
            var label = $"{name} {id.ToString(provider: CultureInfo.InvariantCulture)}";
            var startTicks = tree[id].Started.ToUniversalTime().Ticks;
            DateTimeOffset? idleSince = (idle.TryGetValue(key: (id, startTicks), value: out var idleStart) ? idleStart.Since : null);

            if (tracked is { } kind) {
                starts.Add(item: new HostRunningStart(Id: id, Kind: kind, StartTicks: startTicks, CpuSeconds: cpuSeconds, IdleSince: idleSince));
            }

            // A device process that has gone idle gives its place on the GPU back.
            if ((holder is null) && (idleSince is null) && !own.Contains(item: id) && HostProcesses.IsGpuWork(commandLine: commandLine, name: name)) {
                holder = label;
            }
            // A heavy test run that has gone idle is not running its suite, so a quiet window stops waiting for it.
            if ((heavy is null) && (idleSince is null) && !own.Contains(item: id) && HostProcesses.IsHeavyTest(commandLine: commandLine, name: name)) {
                heavy = label;
            }
            if (HostProcesses.IsReuseNode(commandLine: commandLine, name: name)) {
                reuse++;
            }
        }

        var holds = Holds(idle: idle, self: self, tree: tree);

        // A hold whose work opens a device holds the GPU from its grant, before its device process appears, until it goes idle.
        if ((holder is null) && (holds.FirstOrDefault(predicate: hold => hold.Device && (hold.IdleSince is null) && !own.Contains(item: hold.Id)) is { Holder: not null } device)) {
            holder = $"{device.Holder} (its {device.Lease} lease, PID {device.Id.ToString(provider: CultureInfo.InvariantCulture)})";
        }

        var memory = ((includeIdleDevice || (holder is not null)) ? m_gpu.Read() : null);

        var sample = new HostSample(
            At: DateTimeOffset.UtcNow,
            CpuPercent: cpu,
            FreeDiskGb: FreeDiskGb(availableBytes: AvailableDiskBytes, directory: checkoutRoot),
            FreeRamGb: FreeRamGb(),
            GpuHolder: holder,
            ReuseNodes: reuse,
            HeavyTestHolder: heavy,
            Starts: starts,
            Holds: holds,
            DeviceTotalGb: (memory?.TotalGb ?? double.NaN),
            DeviceUsedGb: (memory?.UsedGb ?? double.NaN)
        );
        // Every host sampler (including the benchmark recorder) feeds the same observer while starts run, so a start that
        // has gone idle is marked for every CLI process whichever one is watching.
        if (LeaseRoot is { } root) { HostIdleness.Session.Observe(clock: TimeProvider.System, reading: sample, root: root); }

        return sample;
    }
}
