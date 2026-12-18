using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Puck.Abstractions;

namespace Puck.Launcher.Setup;

// Suspending without first proving permission to arm an automatic wake would strand the session.
// CLOCK_BOOTTIME includes time asleep. CLOCK_MONOTONIC excludes it, even across a wall clock correction.
internal static class WakeAlarm {
    private const int BootAlarm = 9;
    private const int BootTime = 7;
    private const int Monotonic = 1;

    [DllImport("libc", EntryPoint = "timerfd_create", SetLastError = true)]
    private static extern int Create(int clock, int flags);
    [DllImport("libc", EntryPoint = "timerfd_settime", SetLastError = true)]
    private static extern int Arm(SafeFileHandle fd, int flags, long[] value, nint previous);
    [DllImport("libc", EntryPoint = "clock_gettime", SetLastError = true)]
    private static extern int Read(int clock, long[] time);

    private static double Seconds(int clock) {
        var time = new long[2];
        Native.Check(Read(clock, time));
        return time[0] + time[1] / 1e9;
    }

    public static async Task<(double? Seconds, string Reason)> TrySleepAsync(CancellationToken token) {
        if (!OperatingSystem.IsLinux()) { return (null, "No Linux wake alarm on this system."); }
        if (!File.Exists("/usr/bin/systemctl")) { return (null, "No systemd suspend service."); }
        var fd = Create(BootAlarm, 0x80000);
        if (fd < 0) { return (null, $"No unprivileged wake alarm (errno {Marshal.GetLastPInvokeError()}). No suspend attempted."); }
        using var alarm = new SafeFileHandle(fd, ownsHandle: true);
        if (Arm(alarm, 0, [0, 0, 30, 0], 0) != 0) { return (null, $"Cannot arm automatic wake (errno {Marshal.GetLastPInvokeError()})."); }
        var before = Seconds(BootTime) - Seconds(Monotonic);
        var result = await ChildProcess.RunAsync("/usr/bin/systemctl", ["suspend", "--no-ask-password"], timeout: TimeSpan.FromSeconds(10), cancellationToken: token);
        if (result.ExitCode != 0) { return (null, $"Suspend unavailable without prompting. {result.Stderr}"); }
        var deadline = Seconds(Monotonic) + 12;
        while (Seconds(Monotonic) < deadline) {
            var elapsed = Seconds(BootTime) - Seconds(Monotonic) - before;
            if (elapsed > 1) { return (elapsed, "Resumed"); }
            await Task.Delay(200, token);
        }
        return (0, "Suspend returned without a measured sleep.");
    }
}
