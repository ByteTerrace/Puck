using System.Diagnostics;
using System.Globalization;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Launcher;

namespace Puck.World;

/// <summary>
/// What a release writes to its log so a run nobody watched can be judged afterwards (the launcher keeps standard error as the
/// run's log): the graphics device once it opened, the time to the first frame and to the first that draws the world, the frames of every minute, and each time
/// the process stood still, which is how a sleeping machine looks from inside. It reads what the host already counts, once
/// a second beside the frames, and asks nothing of one.
/// </summary>
internal static class WorldRunReport {
    private const double SlowMilliseconds = 33.4;

    private static readonly TimeSpan Every = TimeSpan.FromSeconds(seconds: 1);
    private static readonly TimeSpan Summary = TimeSpan.FromMinutes(minutes: 1);
    // Far past any stall of a running machine's scheduler, and shorter than any sleep.
    private static readonly TimeSpan StoodStill = TimeSpan.FromSeconds(seconds: 10);

    /// <summary>Starts the report.</summary>
    /// <param name="device">The device the host renders on, or <see langword="null"/> for a host without one.</param>
    /// <param name="firstFrame">Completes when the first frame is produced.</param>
    /// <param name="worldDrawn">Completes when the world is first drawn: the window's wait screen gave way to the root's
    /// first current image (<see cref="Puck.Launcher.HostWaitScreen.WorldShown"/>).</param>
    /// <param name="frames">The host's frame timeline, or <see langword="null"/> for a host without frames.</param>
    /// <param name="output">Where the lines go.</param>
    /// <param name="stopping">Ends the report.</param>
    /// <returns>A task that completes when the report has ended.</returns>
    [OffPool(reason: OffPoolReason.Tool)]
    public static Task Start(IGpuDeviceContext? device, Task firstFrame, Task worldDrawn, HostFrameTimeline? frames, TextWriter output, CancellationToken stopping) {
        // Each moment is taken when it happens; the loop below only writes it down.
        Task<double> At(Task moment) => moment.ContinueWith(cancellationToken: stopping, continuationFunction: static _ => ProcessClock.SecondsAt(timestamp: Stopwatch.GetTimestamp()), continuationOptions: TaskContinuationOptions.ExecuteSynchronously, scheduler: TaskScheduler.Default);
        var (shown, drawn) = (At(moment: firstFrame), At(moment: worldDrawn));

        return Task.Run(function: () => RunAsync(device: device, firstFrame: shown, frames: frames, output: output, stopping: stopping, worldDrawn: drawn));
    }

    private static async Task RunAsync(IGpuDeviceContext? device, Task<double> firstFrame, Task<double> worldDrawn, HostFrameTimeline? frames, TextWriter output, CancellationToken stopping) {
        var clock = DateTime.UtcNow;
        var minute = new Minute(frames: frames);
        bool named = (device is null), started = false, drawn = false;

        using var timer = new PeriodicTimer(period: Every);

        while (await NextAsync(stopping: stopping, timer: timer).ConfigureAwait(continueOnCapturedContext: false)) {
            var now = DateTime.UtcNow;

            // The wall clock goes on while a machine sleeps and this loop does not.
            if ((now - clock) > StoodStill) {
                output.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[run: stood still from {clock:HH:mm:ss} to {now:HH:mm:ss} UTC ({(now - clock).TotalSeconds:F0} s): the machine slept, or the process was stopped]"));
                minute.Restart();
            }
            clock = now;
            if (!named && (device!.Identity is { } identity)) {
                output.WriteLine(value: $"[run: graphics {identity.Backend} on {identity.AdapterName}, driver {identity.DriverName} {identity.DriverVersion}, API {identity.ApiVersion}]");
                named = true;
            }
            // The frames themselves say one was made, should the clock's first frame never be told.
            if (!started && (firstFrame.IsCompletedSuccessfully || ((frames?.Recorded ?? 0L) > 0L))) {
                output.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[run: first frame {(firstFrame.IsCompletedSuccessfully ? firstFrame.Result : ProcessClock.SecondsAt(timestamp: Stopwatch.GetTimestamp())):F1} s after the start]"));
                started = true;
                minute.Restart();
            }
            if (!drawn && worldDrawn.IsCompletedSuccessfully) {
                output.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[run: world drawn {worldDrawn.Result:F1} s after the start]"));
                drawn = true;
            }
            if (started) { minute.Read(output: output); }
        }
    }

    private static async Task<bool> NextAsync(PeriodicTimer timer, CancellationToken stopping) {
        try {
            return await timer.WaitForNextTickAsync(cancellationToken: stopping).ConfigureAwait(continueOnCapturedContext: false);
        } catch (OperationCanceledException) {
            return false;
        }
    }

    // The frames since the last line, read each second so the timeline's ring never overwrites one unread.
    private sealed class Minute(HostFrameTimeline? frames) {
        private long m_began = Stopwatch.GetTimestamp();
        private int m_count;
        private long m_from = (frames?.Recorded ?? 0L);
        private int m_slow;
        private double m_worst;

        public void Restart() {
            m_began = Stopwatch.GetTimestamp();
            m_count = m_slow = 0;
            m_from = (frames?.Recorded ?? 0L);
            m_worst = 0.0;
        }
        public void Read(TextWriter output) {
            if (frames is null) { return; }
            var to = frames.Recorded;
            var (read, slow, _, worst) = frames.Scan(budgetMilliseconds: SlowMilliseconds, from: m_from, to: to);

            m_count += read;
            m_from = to;
            m_slow += slow;
            m_worst = Math.Max(val1: m_worst, val2: worst);
            var elapsed = Stopwatch.GetElapsedTime(startingTimestamp: m_began);

            if (elapsed < Summary) { return; }
            output.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[run: {m_count} frames in {elapsed.TotalSeconds:F0} s ({(m_count / elapsed.TotalSeconds):F1} a second), {m_slow} with over {SlowMilliseconds:F0} ms of work, the longest {m_worst:F1} ms]"));
            Restart();
        }
    }
}
