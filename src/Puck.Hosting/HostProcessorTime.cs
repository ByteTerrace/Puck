using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Puck.Hosting;

/// <summary>
/// The machine's CPU time counters: the idle and total time summed over every logical processor since boot, and a
/// process's own CPU time. Windows reads them through kernel32's <c>GetSystemTimes</c>, Linux through <c>/proc/stat</c>;
/// both are a system call or one small file read, so a sampler can read them several times a second.
/// </summary>
public static partial class HostProcessorTime {
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    /// <summary>Gets the ticks <see cref="CpuTimes"/> counts in one second: 100-nanosecond units on Windows, jiffies on Linux.</summary>
    public static double TicksPerSecond => (OperatingSystem.IsWindows() ? 10_000_000.0 : 100.0);

    /// <summary>Reads the machine's idle and total CPU time, summed over every logical processor, since boot.</summary>
    /// <returns>The idle and total time in <see cref="TicksPerSecond"/> ticks, or <see langword="null"/> when the platform cannot say.</returns>
    public static (ulong Idle, ulong Total)? CpuTimes() {
        if (OperatingSystem.IsWindows()) {
            // Kernel time includes idle time.
            return (GetSystemTimes(idle: out var idle, kernel: out var kernel, user: out var user)
                ? (idle, (kernel + user))
                : null);
        }
        if (OperatingSystem.IsLinux()) {
            try {
                var fields = File.ReadLines(path: "/proc/stat").First().Split(options: StringSplitOptions.RemoveEmptyEntries, separator: ' ').Skip(count: 1).Select(selector: static field => ulong.Parse(provider: CultureInfo.InvariantCulture, s: field)).ToArray();

                // user nice system idle iowait irq softirq steal: idle and iowait are not busy.
                return ((fields[3] + fields[4]), fields.Take(count: 8).Aggregate(func: static (sum, field) => (sum + field), seed: 0UL));
            } catch (Exception exception) when (exception is IOException or FormatException or IndexOutOfRangeException or UnauthorizedAccessException) {
                return null;
            }
        }

        return null;
    }
    /// <summary>Reads the CPU time a process has used in total.</summary>
    /// <param name="process">The process.</param>
    /// <returns>The seconds, or NaN when the platform will not say (the process exited, or belongs to another user).</returns>
    public static double CpuSeconds(Process process) {
        try {
            return process.TotalProcessorTime.TotalSeconds;
        } catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException) {
            return double.NaN;
        }
    }
    /// <summary>Reads the CPU time this process has used in total.</summary>
    /// <returns>The seconds.</returns>
    public static double OwnCpuSeconds() => Environment.CpuUsage.TotalTime.TotalSeconds;
}
