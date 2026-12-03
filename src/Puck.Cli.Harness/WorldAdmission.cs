namespace Puck.Cli;

/// <summary>The host admission (<c>HostAdmission</c>, in this harness) that <c>puck gate</c>,
/// <c>puck affected</c> and <c>puck lease heavy|gpu</c> wait on, as the World starts reach it. The harness installs it by default; <see cref="Install"/> can replace it for a test. A World process passes it inside <see cref="WorldLaunch.Admit"/> before every process a verb
/// starts (each replica of <c>puck test --reproduce</c> and <c>--workers</c>, a sweep's legs, a canary's boots); a World
/// booted inside this process (<c>puck bench</c>, <c>puck determinism</c>) passes it through <see cref="WaitInProcess"/>,
/// and a heavy verb working in its own process (<c>mesh audit</c>, <c>mesh preview</c>, <c>mesh scene</c>) through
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
    /// bound, and prints what holds it back on standard error. The World shows no process of its own, so its reservation of
    /// the World's expected peak lasts until the returned admission is disposed, which the World's holder does when it
    /// disposes the World.</summary>
    /// <param name="step">The step's name, for the wait lines.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <returns>The admission, which gives the reservation back when disposed; disposing it twice is harmless, and it holds
    /// nothing when no admission is installed.</returns>
    /// <exception cref="HostAdmissionRefusedException">The bound passed first.</exception>
    public static IDisposable WaitInProcess(string step, CancellationToken cancellationToken = default) {
        IDisposable? reservation = null;

        if (!TryAdmitAsync(bound: null, cancellationToken: cancellationToken, device: false, heavySuite: false, kind: HostStartKind.HeadlessWorld, reserve: true, stage: null, step: step, reserved: (held => reservation = held)).GetAwaiter().GetResult()) {
            throw new HostAdmissionRefusedException(step: step);
        }

        return (reservation ?? EmptyAdmission.Instance);
    }
    /// <summary>Holds the machine's heavy lease for a heavy verb's work in this process (<see cref="HeavyLease.Hold"/>), admitted
    /// by the installed admission on the verb's expected peak class: the one door by which a verb that bakes, audits or
    /// traces in its own process, rather than in a World it starts, takes host admission before its work. The lease's queue,
    /// headroom wait and wait lines are <c>puck lease heavy</c>'s, so two such verbs started together share the machine by
    /// measured headroom, and the second waits, printing why on standard error, or is refused. It nests beneath an
    /// ancestor's heavy lease, and holds nothing when no admission is installed (a test) or no checkout owns a lease root.</summary>
    /// <param name="verb">The verb, which names the holder in the lease and in its wait lines.</param>
    /// <param name="kind">The verb's expected peak class, from its own estimate of the work: <see cref="HostStartKind.Step"/>
    /// for a bounded focused run, <see cref="HostStartKind.HeavySuite"/> otherwise.</param>
    /// <param name="waitSeconds">The seconds the verb waits for the lease and headroom (its <see cref="HeavyLease.WaitOption"/>);
    /// zero refuses at once.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <returns>The hold, which the verb disposes when its work ends.</returns>
    /// <exception cref="HostAdmissionRefusedException">The machine had no headroom within the wait, or the work can never fit
    /// on it.</exception>
    /// <exception cref="TimeoutException">The lease stayed held exclusively or queued past the wait.</exception>
    public static IDisposable HoldHeavy(string verb, HostStartKind kind, int waitSeconds, CancellationToken cancellationToken = default) {
        if ((Installed is not { } admit) || (Puck.RepositoryPaths.FindRoot() is not { } checkout) || !CliGit.TryResolveMainCheckout(mainCheckout: out _, repository: checkout)) { return EmptyAdmission.Instance; }

        return HeavyLease.Hold(admit: admit, cancellationToken: cancellationToken, clock: TimeProvider.System, kind: kind, repositoryRoot: checkout, verb: verb, wait: TimeSpan.FromSeconds(seconds: waitSeconds));
    }
    private sealed class EmptyAdmission : IDisposable {
        public static readonly EmptyAdmission Instance = new();

        public void Dispose() { }
    }

    /// <summary>Waits until the host can take a start, at most <paramref name="bound"/>, printing what holds it back on
    /// standard error.</summary>
    /// <param name="step">The step's name, for the wait lines.</param>
    /// <param name="device">Whether the start opens a GPU device, and so also waits while the GPU is full beside another
    /// working device holder.</param>
    /// <param name="heavySuite">Whether the start runs under the heavy lease.</param>
    /// <param name="kind">What the start is (<see cref="HostStartProfile"/>), which sets the commit it is expected to peak at.</param>
    /// <param name="bound">How long to wait, at most, or <see langword="null"/> for the admission's own bound.</param>
    /// <param name="reserve">Whether an admitted start reserves its expected peak.</param>
    /// <param name="stage">Receives what the wait is on, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <param name="checkout">The start's checkout, or null for the current checkout.</param>
    /// <param name="reserved">Receives the reservation of a start that runs inside this process (<see cref="HostAdmit"/>), or
    /// <see langword="null"/>.</param>
    /// <returns><see langword="true"/> once admitted; <see langword="false"/> when the bound passed first.</returns>
    internal static Task<bool> TryAdmitAsync(string step, bool device, bool heavySuite, HostStartProfile kind, TimeSpan? bound, bool reserve, Action<string>? stage, CancellationToken cancellationToken, string? checkout = null, Action<IDisposable>? reserved = null) {
        if (Installed is not { } admit) { return Task.FromResult(result: true); }

        checkout ??= (CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root) ? root : Environment.CurrentDirectory);

        return admit(checkout: checkout, step: step, device: device, heavySuite: heavySuite, profile: kind, bound: bound, reserve: reserve, progress: Console.Error, stage: stage, cancellationToken: cancellationToken, reserved: reserved);
    }
}
