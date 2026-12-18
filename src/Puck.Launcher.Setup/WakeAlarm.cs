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

        Native.Check(result: Read(clock: clock, time: time));
        return (time[0] + (time[1] / 1e9));
    }

    public static async Task<(double? Seconds, string Reason)> TrySleepAsync(CancellationToken token) {
        if (!OperatingSystem.IsLinux()) { return (null, "No Linux wake alarm on this system."); }
        if (!File.Exists(path: "/usr/bin/systemctl")) { return (null, "No systemd suspend service."); }
        var fd = Create(clock: BootAlarm, flags: 0x80000);

        if (fd < 0) { return (null, $"No unprivileged wake alarm (errno {Marshal.GetLastPInvokeError()}). No suspend attempted."); }
        using var alarm = new SafeFileHandle(fd, ownsHandle: true);

        if (Arm(fd: alarm, flags: 0, previous: 0, value: [0, 0, 30, 0]) != 0) { return (null, $"Cannot arm automatic wake (errno {Marshal.GetLastPInvokeError()})."); }
        var before = (Seconds(clock: BootTime) - Seconds(clock: Monotonic));
        var result = await ChildProcess.RunAsync("/usr/bin/systemctl", ["suspend", "--no-ask-password"], timeout: TimeSpan.FromSeconds(seconds: 10), cancellationToken: token);

        if (result.ExitCode != 0) { return (null, $"Suspend unavailable without prompting. {result.Stderr}"); }
        var deadline = (Seconds(clock: Monotonic) + 12);

        while (Seconds(clock: Monotonic) < deadline) {
            var elapsed = ((Seconds(clock: BootTime) - Seconds(clock: Monotonic)) - before);

            if (elapsed > 1) { return (elapsed, "Resumed"); }
            await Task.Delay(cancellationToken: token, millisecondsDelay: 200);
        }
        // A request the system accepted but never carried out tested nothing about the game.
        return (null, "systemd accepted the suspend, but the machine did not sleep within 12 s.");
    }
}
