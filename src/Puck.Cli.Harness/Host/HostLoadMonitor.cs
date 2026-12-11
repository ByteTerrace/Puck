using Puck.Maths;
using System.Globalization;

namespace Puck.Cli.Host;

/// <summary>One reading of the machine an agent runs on.</summary>
/// <param name="At">When the reading was taken.</param>
/// <param name="CpuPercent">CPU busy percentage over the interval that ended with this reading.</param>
/// <param name="FreeRamGb">Free physical memory, in gigabytes; a reading to report, which no admission judges.</param>
/// <param name="FreeDiskGb">Free space on the drive holding the checkout, in gigabytes.</param>
/// <param name="GpuHolder">The process holding the GPU (its name and id), or <see langword="null"/> when none does.</param>
/// <param name="ReuseNodes">MSBuild nodes left running for reuse (a build or restore run without
/// <c>-nodeReuse:false</c>).</param>
/// <param name="HeavyTestHolder">A heavy test run (<see cref="HostProcesses.IsHeavyTest"/>) the reading process did not
/// start, its name and id, or <see langword="null"/> when none runs.</param>
/// <param name="Starts">The running processes the host tracks (<see cref="HostProcesses.RunningStart"/>), or
/// <see langword="null"/> when the reading lists none.</param>
/// <param name="Holds">The gpu and heavy holds other processes were admitted to (<see cref="CliLease.AdmittedHolds"/>), each with
/// its holder's process tree's CPU time measured, or <see langword="null"/> when the reading lists none. The reading process's
/// own holds and its ancestors' are left out: its own starts cover the first, and its work spends the second.</param>
/// <param name="DeviceTotalGb">The dedicated video memory the GPU has, in gigabytes; NaN when the platform reports none
/// (<see cref="HostLoadThresholds.DeviceHasHeadroom"/>).</param>
/// <param name="DeviceUsedGb">The dedicated video memory every process holds on the busiest adapter, in gigabytes; NaN when
/// the platform reports none.</param>
public readonly record struct HostSample(DateTimeOffset At, double CpuPercent, double FreeRamGb, double FreeDiskGb, string? GpuHolder, int ReuseNodes, string? HeavyTestHolder = null, IReadOnlyList<HostRunningStart>? Starts = null, IReadOnlyList<HostLeaseHold>? Holds = null, double DeviceTotalGb = double.NaN, double DeviceUsedGb = double.NaN);
/// <summary>A running process the host tracks: a World, a test-batch worker or a heavy test run.</summary>
/// <param name="Id">The process id.</param>
/// <param name="Kind">What the process is (<see cref="HostProcesses.RunningStart"/>).</param>
/// <param name="StartTicks">The process's UTC start ticks, which with <paramref name="Id"/> identify it: a recycled id is
/// another process.</param>
/// <param name="CpuSeconds">The CPU time the process has used in total, in seconds; NaN when the reading does not report it,
/// which never counts the process as idle.</param>
/// <param name="IdleSince">When the process was last seen using CPU, from the idle mark another observer recorded
/// (<see cref="StartIdleness"/>), or <see langword="null"/> when none marks it idle.</param>
public readonly record struct HostRunningStart(int Id, HostStartKind Kind, long StartTicks = 0, double CpuSeconds = double.NaN, DateTimeOffset? IdleSince = null) {
    /// <summary>Gets a phrase for a reading to append when the process is idle, such as <c> idle since 12:03:00Z</c>; empty
    /// when none marks it idle.</summary>
    public string IdleNote => ((IdleSince is { } since) ? string.Create(provider: CultureInfo.InvariantCulture, handler: $" idle since {since.UtcDateTime:HH:mm:ss}Z") : string.Empty);
}
/// <summary>A lease another process holds for admitted work, with the CPU time of the process tree that work runs in
/// measured.</summary>
/// <param name="Lease">The resource: gpu or heavy.</param>
/// <param name="Holder">The holder name.</param>
/// <param name="Id">The holder's process id.</param>
/// <param name="StartTicks">The holder process's UTC start ticks.</param>
/// <param name="Kind">What the hold's work is (<see cref="CliLease.AdmittedHold.Kind"/>).</param>
/// <param name="Device">Whether the work opens a GPU device.</param>
/// <param name="CpuSeconds">The CPU time the holder and its live descendants have used, in seconds; NaN when none of them
/// reports it.</param>
/// <param name="Members">The ids of the holder and every descendant process.</param>
/// <param name="IdleSince">When the holder's tree was last seen using CPU, from the idle mark an observer recorded
/// (<see cref="StartIdleness"/>), or <see langword="null"/> when none marks it idle; an idle hold gives its device back.</param>
public readonly record struct HostLeaseHold(string Lease, string Holder, int Id, long StartTicks, HostStartKind Kind, bool Device, double CpuSeconds, IReadOnlyList<int> Members, DateTimeOffset? IdleSince = null);
/// <summary>The thresholds that turn readings into admission lines. A threshold left out is never judged, so with
/// none the monitor reports only GPU transitions.</summary>
/// <param name="CapacityCpuPercent">CAPACITY needs the CPU mean below this.</param>
/// <param name="PressureDiskGb">PRESSURE when free disk is below this.</param>
/// <param name="DeviceFullPercent">The share of the GPU's dedicated video memory, in percent, at or over which the device
/// has no headroom for a further device start while another device holder is working (<see cref="DeviceHasHeadroom"/>); not
/// judged when null.</param>
public sealed record HostLoadThresholds(double? CapacityCpuPercent, double? PressureDiskGb, double? DeviceFullPercent = null) {
    /// <summary>The share of the GPU's dedicated video memory, in percent, at or over which a further device start finds the
    /// device full: what is left is the desktop's margin, and the driver is evicting video memory to system memory, so
    /// another World would slow every World on the device. Under it a World runs beside another: a device shares its time
    /// between Worlds without failing, and a World sizes its device pool from the budget the driver reports it, so it takes
    /// what the others leave.</summary>
    public const double DefaultDeviceFullPercent = 95;

    /// <summary>Gets whether the device has room for a further device start beside the one that is working: the dedicated
    /// video memory in use is under <see cref="DeviceFullPercent"/> of the device's. A device the platform cannot measure
    /// has none to show, so it reads as full (a further device start waits for the working holder, as one waits for any
    /// resource it cannot size); a threshold left out never holds a reading back.</summary>
    /// <param name="reading">The reading.</param>
    /// <returns><see langword="true"/> when the device has room or is not judged.</returns>
    public bool DeviceHasHeadroom(HostSample reading) => ((DeviceFullPercent is not { } percent) || (double.IsFinite(d: reading.DeviceTotalGb) && double.IsFinite(d: reading.DeviceUsedGb) && (reading.DeviceUsedGb < (reading.DeviceTotalGb * percent / 100.0))));
    /// <summary>The free disk, in gigabytes, below which every machine is under pressure. A build and a suite write the
    /// same outputs whatever the machine's size, so this one threshold does not scale.</summary>
    public const double DiskPressureGb = 10;

    private static readonly Lazy<HostLoadThresholds> MachineThresholds = new(valueFactory: static () => For(logicalProcessors: Environment.ProcessorCount));

    /// <summary>The thresholds for the machine this process runs on (<see cref="For"/> of its logical processors), read
    /// once.</summary>
    public static HostLoadThresholds ThisMachine => MachineThresholds.Value;

    /// <summary>Returns the thresholds for a machine of a given size. The CPU threshold leaves idle logical processors for
    /// the work being admitted: three, but never fewer than 40% of the machine nor more than half of it. Free disk under
    /// <see cref="DiskPressureGb"/> is pressure on every machine. A six-thread machine gets CPU below 50%; a 16-thread
    /// machine gets CPU below 60%.</summary>
    /// <param name="logicalProcessors">The logical processors.</param>
    /// <returns>The thresholds.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="logicalProcessors"/> is less than one.</exception>
    public static HostLoadThresholds For(int logicalProcessors) {
        ArgumentOutOfRangeException.ThrowIfLessThan(other: 1, value: logicalProcessors);

        var idle = Math.Clamp(max: (0.5 * logicalProcessors), min: (0.4 * logicalProcessors), value: 3.0);

        return new HostLoadThresholds(
            CapacityCpuPercent: Math.Round(digits: 1, value: (100.0 * (1.0 - (idle / logicalProcessors)))),
            DeviceFullPercent: DefaultDeviceFullPercent,
            PressureDiskGb: DiskPressureGb
        );
    }
}
/// <summary>
/// Turns a stream of <see cref="HostSample"/>s into the lines an agent admits or holds work by. It reads nothing itself,
/// so every rule is a law over injected samples:
/// <list type="bullet">
/// <item><c>GPU busy (&lt;holder&gt;) …</c> or <c>GPU idle …</c> once at the first sample and on every change after;</item>
/// <item><c>PRESSURE &lt;why&gt; …</c> when free disk falls under its pressure threshold, and again when the reasons
/// change;</item>
/// <item><c>CAPACITY …</c> when, without pressure, the CPU mean over the last <c>cpuSamples</c> readings falls under its
/// threshold, once that many readings exist;</item>
/// <item><c>LOADED …</c> when, without pressure, that window shows no capacity, so a watcher sees capacity end.</item>
/// </list>
/// One line per transition: a state that holds prints nothing more. PRESSURE wins over CAPACITY within one reading.
/// </summary>
public sealed class HostLoadMonitor(HostLoadThresholds thresholds, int cpuSamples) {
    private readonly SlidingAggregate<SampleSummaryMonoid, double, SampleSummary> m_cpu = new(capacity: cpuSamples);

    private bool? m_gpuBusy;
    // The admission state last printed (PRESSURE with its reasons, CAPACITY or LOADED), or null before the first.
    private string? m_admission;

    /// <summary>Whether the latest reading has capacity, whether or not this reading printed its CAPACITY line.</summary>
    public bool HasCapacity { get; private set; }
    /// <summary>Gets the latest reading's admission state (<c>PRESSURE</c> with its reasons, <c>CAPACITY</c> or
    /// <c>LOADED</c>), or <see langword="null"/> before capacity can be judged.</summary>
    public string? Admission => m_admission;
    /// <summary>Gets the CPU mean, in percent, over the readings the window holds.</summary>
    public double CpuMean => ((m_cpu.Count == 0) ? double.NaN : m_cpu.Aggregate.Mean);

    /// <summary>What capacity is waiting on, including an incomplete CPU window; null only with capacity.</summary>
    public string? CapacityWait { get; private set; } = "collecting CPU samples";

    private static string Number(double value) => value.ToString(format: "0.0", provider: CultureInfo.InvariantCulture);

    /// <summary>Takes one reading and returns the lines it produces, in order: the GPU line, then PRESSURE or
    /// CAPACITY.</summary>
    /// <param name="sample">The reading.</param>
    /// <returns>Zero or more lines.</returns>
    public IReadOnlyList<string> Observe(HostSample sample) {
        List<string> lines = [];

        m_cpu.Push(value: sample.CpuPercent);

        var mean = m_cpu.Aggregate.Mean;
        var values = $"cpu={mean.ToString(format: "0", provider: CultureInfo.InvariantCulture)}% freeRAM={Number(value: sample.FreeRamGb)}GB freeDisk={Number(value: sample.FreeDiskGb)}GB reuseNodes={sample.ReuseNodes.ToString(provider: CultureInfo.InvariantCulture)}";
        var busy = (sample.GpuHolder is not null);

        if (m_gpuBusy != busy) {
            lines.Add(item: (busy
                ? $"GPU busy ({sample.GpuHolder}) {values}"
                : $"GPU idle {values}"
            ));
            m_gpuBusy = busy;
        }

        List<string> pressure = [];

        if ((thresholds.PressureDiskGb is { } disk) && (sample.FreeDiskGb < disk)) {
            pressure.Add(item: $"freeDisk<{Number(value: disk)}GB");
        }

        // Capacity and its explanation come from the same decision, so quiet cannot call a cold window loaded
        // or blame an instantaneous CPU reading when it is the rolling mean that fails.
        var waits = new List<string>(pressure);
        if (thresholds.CapacityCpuPercent is not { } cpu) {
            waits.Add("capacity thresholds unavailable");
        } else {
            if (m_cpu.Count < cpuSamples) { waits.Add($"collecting CPU samples: {m_cpu.Count} of {cpuSamples}"); }
            else if (!(mean < cpu)) { waits.Add($"cpu mean={Number(mean)}% (needs under {Number(cpu)}%)"); }
        }
        HasCapacity = waits.Count == 0;
        CapacityWait = HasCapacity ? null : string.Join("; ", waits);

        // Capacity is judged only with its CPU threshold and a full window; until then a reading without pressure has
        // no admission state, and the next one that does prints.
        var judged = ((thresholds.CapacityCpuPercent is not null) && (m_cpu.Count == cpuSamples));
        var admission = ((pressure.Count != 0)
            ? $"PRESSURE {string.Join(separator: ',', values: pressure)}"
            : (HasCapacity
                ? "CAPACITY"
                : (judged ? "LOADED" : null)));

        if (admission != m_admission) {
            if (admission is not null) {
                lines.Add(item: $"{admission} {values}");
            }

            m_admission = admission;
        }

        return lines;
    }
}
