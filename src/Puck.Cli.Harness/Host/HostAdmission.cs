using System.Globalization;

namespace Puck.Cli.Host;

/// <summary>Bounded admission by the machine's host-load thresholds (<see cref="HostLoadThresholds.For"/>), the one
/// admission every heavy start passes: the gate and <c>affected</c> for their steps, <c>puck lease heavy</c> and
/// <c>puck lease gpu</c> for their commands, and the MCP adapter for a World it starts. A step waits while free disk is
/// under the pressure threshold, since running out of disk is what fails a build or a heavy suite. Memory is never judged: a
/// start is admitted by what it would take from the other work on the machine, and a World's own memory account paces the
/// memory it uses. A busy CPU only slows a step, so the CPU is advisory for a lone start: a step admitted over the CPU
/// threshold runs, and the admission prints the load it ran under. A heavy start beside another process's running heavy hold
/// also waits while the CPU is at or over the capacity threshold, since it would take the cores that work is using. A step
/// that opens a device likewise waits only while another device holder (a device process or another process's hold for device
/// work that has not gone idle) is working and the GPU's measured video memory in use is the whole of the device's
/// (<see cref="HostLoadThresholds.DeviceHasHeadroom"/>), so devices share the GPU by measured headroom; any other step never
/// waits on a GPU holder. A wait is the host's timed wait on the caller's token, never a spin.</summary>
public static class HostAdmission {
    /// <summary>How long a step waits before it is refused.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(minutes: 30);
    /// <summary>How often a wait samples the machine.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(seconds: 10);
    /// <summary>How long a wait goes without printing before it prints that it is still waiting.</summary>
    public static readonly TimeSpan Heartbeat = TimeSpan.FromMinutes(minutes: 10);

    // What holds a reading back on disk, or null: free disk is under the pressure threshold.
    private static string? DiskShort(HostSample reading, HostLoadThresholds thresholds) => ((reading.FreeDiskGb >= (thresholds.PressureDiskGb ?? 0))
        ? null
        : string.Create(provider: CultureInfo.InvariantCulture, handler: $"freeDisk={reading.FreeDiskGb:0.0}GB (admission needs at least {thresholds.PressureDiskGb:0.0}GB)"));
    // What holds the step back, named so a wait that lasts can be traced to a process or a threshold: the line a wait
    // prints, and the shorter phrase a caller shows as the stage it is in.
    private static (string Line, string Stage) Reason(string? gpu, string? cpu, string? disk) {
        if (gpu is not null) { return ($"the GPU is held by {gpu}", $"the GPU, held by {gpu}"); }
        if (cpu is not null) { return (cpu, "CPU headroom beside the running heavy work"); }

        return ($"no disk headroom: {disk}", $"disk headroom: {disk}");
    }
    // What holds a heavy start back on CPU, or null: another process's heavy hold is running and the CPU is at or over the
    // capacity threshold. A lone heavy start is never held back on CPU, which only slows it; a further one would take cores
    // the running heavy work is using.
    private static string? Crowded(HostSample reading, HostLoadThresholds thresholds) {
        var running = (reading.Holds ?? []).Where(predicate: static hold => (hold.Lease == "heavy")).ToArray();

        return (((running.Length > 0) && (thresholds.CapacityCpuPercent is { } capacity) && (reading.CpuPercent >= capacity))
            ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"no CPU headroom: cpu={reading.CpuPercent:0}% with {running.Length} other heavy holder(s) running ({string.Join(separator: ", ", values: running.Select(selector: static hold => $"{hold.Holder} PID {hold.Id}"))}); a further heavy start needs cpu under {capacity:0.#}%")
            : null);
    }
    // What holds a device start back, or null: a further device holder is working (the reading names one that is not idle and
    // not this process's own) and the device has no headroom for another (HostLoadThresholds.DeviceHasHeadroom). A lone device
    // start is never held back, and a holder that has gone idle gives its place back: the probe leaves it out.
    private static string? DeviceFull(HostSample reading, HostLoadThresholds thresholds) => (((reading.GpuHolder is { } holder) && !thresholds.DeviceHasHeadroom(reading: reading))
        ? (double.IsFinite(d: reading.DeviceTotalGb) && double.IsFinite(d: reading.DeviceUsedGb)
            ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{holder}, with {reading.DeviceUsedGb:0.0}GB of {reading.DeviceTotalGb:0.0}GB device memory in use")
            : holder)
        : null);
    private static string Span(TimeSpan span) => ((span >= TimeSpan.FromMinutes(minutes: 1))
        ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{span.TotalMinutes:0} minutes")
        : string.Create(provider: CultureInfo.InvariantCulture, handler: $"{span.TotalSeconds:0} seconds"));

    /// <summary>Waits until the host can take <paramref name="step"/>, at most <paramref name="bound"/>, or
    /// <see cref="Timeout"/> (<see cref="CliLease.DefaultWait"/> for a heavy suite) when it is <see langword="null"/>.
    /// CPU load never holds a lone step back.</summary>
    /// <param name="step">The step's name, for the wait lines.</param>
    /// <param name="device">Whether the step opens a GPU device, and so must also wait for the GPU to be idle.</param>
    /// <param name="heavySuite">Whether the step runs heavy work, and so must also wait for CPU headroom while another
    /// process's heavy hold runs.</param>
    /// <param name="sample">Takes one reading.</param>
    /// <param name="clock">The clock the bound is measured on.</param>
    /// <param name="delay">Waits one interval.</param>
    /// <param name="error">Receives the wait lines and the advisory CPU line.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <param name="thresholds">The thresholds a reading is judged by; a run on this machine passes
    /// <see cref="HostLoadThresholds.ThisMachine"/>.</param>
    /// <param name="bound">How long to wait, at most; <see langword="null"/> for the step's own bound.</param>
    /// <param name="stage">Receives what the wait is on, as a phrase such as <c>waiting for the GPU, held by Puck.World
    /// 4120</c>, on every reading that holds the step back; <see langword="null"/> to ignore it.</param>
    /// <param name="grant">Whether this judgement admits the step now; a caller that only waits for headroom to exist, and
    /// judges the step itself later, leaves the advisory CPU line to that judgement.</param>
    /// <returns><see langword="true"/> once the host can take the step; <see langword="false"/> when the bound passed
    /// first.</returns>
    public static bool Wait(string step, bool device, bool heavySuite, Func<HostSample> sample, TimeProvider clock, Action<TimeSpan> delay, TextWriter error, CancellationToken cancellationToken, HostLoadThresholds thresholds, TimeSpan? bound = null, Action<string>? stage = null, bool grant = true) {
        var started = clock.GetTimestamp();
        var limit = (bound ?? (heavySuite ? CliLease.DefaultWait : Timeout));
        var printed = started;
        string? reason = null;

        while (true) {
            cancellationToken.ThrowIfCancellationRequested();

            var reading = sample();
            var gpu = (device ? DeviceFull(reading: reading, thresholds: thresholds) : null);
            var cpu = (heavySuite ? Crowded(reading: reading, thresholds: thresholds) : null);
            var disk = DiskShort(reading: reading, thresholds: thresholds);

            if ((gpu is null) && (cpu is null) && (disk is null)) {
                if (reason is not null) { error.WriteLine(value: $"gate: capacity returned for {step}."); }
                if (grant && (reading.CpuPercent >= (thresholds.CapacityCpuPercent ?? 100))) {
                    error.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"gate: {step} runs under cpu={reading.CpuPercent:0}% (over {thresholds.CapacityCpuPercent}%; CPU load is advisory and only slows the step)."));
                }
                return true;
            }

            var (now, phrase) = Reason(cpu: cpu, disk: disk, gpu: gpu);
            var waited = clock.GetElapsedTime(startingTimestamp: started);

            stage?.Invoke(obj: $"waiting for {phrase}");

            // A holder is named again whenever it changes; a disk reading prints once per wait, not per sample. A wait
            // that has printed nothing for a heartbeat says it is still waiting, and on what.
            if ((reason is null) || ((gpu is not null) && (now != reason))) {
                error.WriteLine(value: $"gate: waiting for host capacity before {step} (at most {Span(span: limit)}): {now}.");
                error.Flush();
                reason = now;
                printed = clock.GetTimestamp();
            } else if (clock.GetElapsedTime(startingTimestamp: printed) >= Heartbeat) {
                error.WriteLine(value: $"gate: still waiting before {step} after {waited.TotalMinutes:0} minutes: {now}.");
                error.Flush();
                printed = clock.GetTimestamp();
            }
            var remaining = (limit - waited);

            if (remaining <= TimeSpan.Zero) {
                error.WriteLine($"gate: refused {step} after {Span(waited)}: {now}.");
                error.Flush();
                return false;
            }
            delay(((remaining < Interval) ? remaining : Interval));
        }
    }
    /// <summary>Waits as <see cref="Wait(string, bool, bool, Func{HostSample}, TimeProvider, Action{TimeSpan}, TextWriter, CancellationToken, HostLoadThresholds, TimeSpan?, Action{string}?, bool)"/>
    /// does, on this machine's thresholds and a reading from <paramref name="probe"/>, sleeping on the host's timer between
    /// readings. It blocks the calling thread.</summary>
    /// <param name="step">The step's name, for the wait lines.</param>
    /// <param name="device">Whether the step opens a GPU device.</param>
    /// <param name="heavySuite">Whether the step runs a heavy suite.</param>
    /// <param name="probe">Reads the machine.</param>
    /// <param name="clock">The clock the bound and the sleeps are measured on.</param>
    /// <param name="error">Receives the wait lines.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <param name="bound">How long to wait, at most; <see langword="null"/> for the step's own bound.</param>
    /// <param name="stage">Receives what the wait is on, or <see langword="null"/>.</param>
    /// <param name="grant">Whether this judgement admits the step now.</param>
    /// <returns><see langword="true"/> once the host can take the step; <see langword="false"/> when the bound passed
    /// first.</returns>
    public static bool Wait(string step, bool device, bool heavySuite, HostProbe probe, TimeProvider clock, TextWriter error, CancellationToken cancellationToken, TimeSpan? bound = null, Action<string>? stage = null, bool grant = true) =>
        Wait(step, device, heavySuite, () => probe.Sample(firstInterval: TimeSpan.FromSeconds(seconds: 1)), clock, delay => Task.Delay(cancellationToken: cancellationToken, delay: delay, timeProvider: clock).GetAwaiter().GetResult(), error, cancellationToken, HostLoadThresholds.ThisMachine, bound, stage, grant);
    /// <summary>Gets the admission the root hands to the verbs that cannot reference this assembly: each call samples with a
    /// <see cref="HostProbe"/> over the caller's checkout and waits on a thread-pool thread.</summary>
    /// <param name="clock">The clock the bound and the sleeps are measured on.</param>
    /// <returns>The admission.</returns>
    public static HostAdmit For(TimeProvider clock) =>
        (checkout, step, device, heavySuite, bound, grant, progress, stage, cancellationToken) => Task.Run(
            function: () => Wait(step, device, heavySuite, new HostProbe(checkoutRoot: checkout), clock, progress, cancellationToken, bound, stage, grant),
            cancellationToken: cancellationToken
        );
}
