namespace Puck.Cli;

/// <summary>The host admission (<c>HostAdmission</c>, in this harness) that <c>puck gate</c>,
/// <c>puck affected</c> and <c>puck lease heavy|gpu</c> wait on, as the World starts reach it. The harness installs it by default; <see cref="Install"/> can replace it for a test. A World process passes it inside <see cref="WorldLaunch.Admit"/> before every process a verb
/// starts (each replica of <c>puck test --reproduce</c> and <c>--workers</c>, a sweep's legs, a canary's boots); a World
/// booted inside this process (<c>puck bench</c>) passes it through <see cref="WaitInProcess"/>,
/// and a heavy verb working in its own process (<c>mesh audit</c>, <c>creation preview</c>, <c>bench scene</c>) through
/// <see cref="HoldHeavy"/>.
/// The wait is the admission's own bounded, heartbeat-printing wait on the host's timer, never a spin, and the waiting
/// process's own descendants and the holds of its ancestors hold back neither a heavy start's CPU wait nor a device step's
/// wait for room on the GPU, so a verb under <c>puck lease heavy</c> or the gate does not wait on its own runs.</summary>
public static class WorldAdmission {
    private static HostAdmit? Installed = Host.HostAdmission.For(clock: TimeProvider.System);

    /// <summary>Overrides the harness's default admission for a test or an explicitly composed host.</summary>
    /// <param name="admit">The admission, or <see langword="null"/> to admit every start at once in a test.</param>
    public static void Install(HostAdmit? admit) => Installed = admit;
    /// <summary>Waits until the host can take a headless World booted inside this process, at most the admission's own
    /// bound, and prints what holds it back on standard error.</summary>
    /// <param name="step">The step's name, for the wait lines.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <exception cref="HostAdmissionRefusedException">The bound passed first.</exception>
    public static void WaitInProcess(string step, CancellationToken cancellationToken = default) {
        if (!TryAdmitAsync(bound: null, cancellationToken: cancellationToken, device: false, heavySuite: false, grant: true, stage: null, step: step).GetAwaiter().GetResult()) {
            throw new HostAdmissionRefusedException(step: step);
        }
    }
    /// <summary>Holds the machine's heavy lease for a heavy verb's work in this process (<see cref="HeavyLease.Hold"/>), admitted
    /// by the installed admission: the one door by which a verb that bakes, audits or traces in its own process, rather than in
    /// a World it starts, takes host admission before its work. The lease's queue, headroom wait and wait lines are
    /// <c>puck lease heavy</c>'s, so two such verbs started together share the machine by measured headroom, and the second
    /// waits, printing why on standard error, or is refused. It nests beneath an ancestor's heavy lease, and holds nothing when
    /// no admission is installed (a test) or no checkout owns a lease root.</summary>
    /// <param name="verb">The verb, which names the holder in the lease and in its wait lines.</param>
    /// <param name="waitSeconds">The seconds the verb waits for the lease and headroom (its <see cref="HeavyLease.WaitOption"/>);
    /// zero refuses at once.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <returns>The hold, which the verb disposes when its work ends. While it is held the process runs below normal
    /// priority, so the work takes the cores other programs leave idle and never the ones they use, as the bake's own
    /// workers and shader compiles do. Disposing it restores the priority.</returns>
    /// <exception cref="HostAdmissionRefusedException">The machine had no headroom within the wait.</exception>
    /// <exception cref="TimeoutException">The lease stayed held exclusively or queued past the wait.</exception>
    public static IDisposable HoldHeavy(string verb, int waitSeconds, CancellationToken cancellationToken = default) {
        var hold = HeavyLease.Unheld;

        if ((Installed is { } admit) && (Puck.RepositoryPaths.FindRoot() is { } checkout) && CliGit.TryResolveMainCheckout(mainCheckout: out _, repository: checkout)) {
            hold = HeavyLease.Hold(admit: admit, cancellationToken: cancellationToken, clock: TimeProvider.System, repositoryRoot: checkout, verb: verb, wait: TimeSpan.FromSeconds(seconds: waitSeconds));
        }

        return new HeavyHold(hold: hold, restore: LowerPriority());
    }
    // Puts this process below normal priority, returning the class to restore, or null when it already runs that low (an
    // enclosing hold lowered it) or the host refuses the change.
    private static System.Diagnostics.ProcessPriorityClass? LowerPriority() {
        try {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var previous = process.PriorityClass;

            if (previous is System.Diagnostics.ProcessPriorityClass.BelowNormal or System.Diagnostics.ProcessPriorityClass.Idle) { return null; }
            process.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;

            return previous;
        } catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException) {
            return null;
        }
    }
    // A heavy hold: the process's priority, given back when it ends, and the lease.
    private sealed class HeavyHold(IDisposable hold, System.Diagnostics.ProcessPriorityClass? restore) : IDisposable {
        private int m_disposed;

        public void Dispose() {
            if (Interlocked.Exchange(location1: ref m_disposed, value: 1) != 0) { return; }
            try {
                if (restore is { } priority) {
                    using var process = System.Diagnostics.Process.GetCurrentProcess();

                    try { process.PriorityClass = priority; } catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException) { }
                }
            } finally {
                hold.Dispose();
            }
        }
    }

    /// <summary>Waits until the host can take a start, at most <paramref name="bound"/>, printing what holds it back on
    /// standard error.</summary>
    /// <param name="step">The step's name, for the wait lines.</param>
    /// <param name="device">Whether the start opens a GPU device, and so also waits while the GPU is full beside another
    /// working device holder.</param>
    /// <param name="heavySuite">Whether the start runs under the heavy lease.</param>
    /// <param name="bound">How long to wait, at most, or <see langword="null"/> for the admission's own bound.</param>
    /// <param name="grant">Whether this judgement admits the start now.</param>
    /// <param name="stage">Receives what the wait is on, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <param name="checkout">The start's checkout, or null for the current checkout.</param>
    /// <returns><see langword="true"/> once admitted; <see langword="false"/> when the bound passed first.</returns>
    internal static Task<bool> TryAdmitAsync(string step, bool device, bool heavySuite, TimeSpan? bound, bool grant, Action<string>? stage, CancellationToken cancellationToken, string? checkout = null) {
        if (Installed is not { } admit) { return Task.FromResult(result: true); }

        checkout ??= (CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root) ? root : Environment.CurrentDirectory);

        return admit(checkout: checkout, step: step, device: device, heavySuite: heavySuite, bound: bound, grant: grant, progress: Console.Error, stage: stage, cancellationToken: cancellationToken);
    }
}
