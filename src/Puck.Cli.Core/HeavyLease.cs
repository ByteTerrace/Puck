using System.CommandLine;
using Puck.Hosting;

namespace Puck.Cli;

/// <summary>The machine-wide heavy lease every heavy run takes the same way: a heavy test suite (<c>puck gate</c>,
/// <c>puck affected</c>) and a heavy verb that works in its own process (<c>mesh audit</c>, <c>mesh preview</c>,
/// <c>mesh scene</c>, the browser engine's publish in <c>official engine</c>, through <c>WorldAdmission.HoldHeavy</c>). Heavy
/// runs share the lease while host admission covers each
/// one's expected peak beside what the others still have to grow, so each admits before holding a slot for execution, under
/// the checkout's lane. A run already under <c>puck lease heavy</c> nests, since <see cref="ProcessInspection.IsAncestor"/>
/// recognizes the holder as its own ancestor, and a heavy verb invoked inside a process that already holds the lease through
/// this class reuses that hold (<see cref="Hold"/>).</summary>
public static class HeavyLease {
    // How many heavy leases this process holds through Acquire: a heavy verb invoked in-process beneath one (a self-invocation
    // through PuckRootCommand) is that hold's work, and acquiring again would queue for a second slot beside its own.
    private static int HeldCount;

    /// <summary>Admits without a hold, then holds the shared heavy lease for the run's execution.</summary>
    /// <param name="repositoryRoot">The checkout whose common Git directory owns the lease.</param>
    /// <param name="holder">The run's name; the lease names the checkout's lane beside it.</param>
    /// <param name="clock">The acquisition clock.</param>
    /// <param name="cancellationToken">Cancels acquisition.</param>
    /// <param name="admit">The shared host admission.</param>
    /// <param name="device">Whether the run also needs an idle device.</param>
    /// <param name="kind">The run's expected peak class: <see cref="HostStartKind.HeavySuite"/> by default, and
    /// <see cref="HostStartKind.Step"/> for a bounded focused run, as <c>puck lease heavy --kind</c> takes it.</param>
    /// <param name="wait">The longest the acquisition waits, queue and headroom together; <see cref="CliLease.DefaultWait"/>
    /// when <see langword="null"/>.</param>
    /// <returns>The lease to dispose after the run exits.</returns>
    /// <exception cref="HostAdmissionRefusedException">The machine had no headroom within <paramref name="wait"/>, or the run
    /// can never fit on it.</exception>
    /// <exception cref="TimeoutException">The lease stayed held or queued past <paramref name="wait"/>.</exception>
    public static IDisposable Acquire(string repositoryRoot, string holder, TimeProvider clock, HostAdmit admit, CancellationToken cancellationToken = default, bool device = false, HostStartKind kind = HostStartKind.HeavySuite, TimeSpan? wait = null) =>
        AcquireProfile(admit: admit, cancellationToken: cancellationToken, clock: clock, device: device, holder: holder, profile: kind, repositoryRoot: repositoryRoot, wait: wait);
    // Acquire for a profile finer than its kind (an offline bake of one document).
    private static IDisposable AcquireProfile(string repositoryRoot, string holder, TimeProvider clock, HostAdmit admit, HostStartProfile profile, CancellationToken cancellationToken, bool device, TimeSpan? wait) {
        var root = CliLease.RootAsync(cancellationToken: cancellationToken, checkout: repositoryRoot).GetAwaiter().GetResult();
        var lease = LeasedAdmission.AcquireAsync(root, "heavy", holder, CliLease.LaneOf(repositoryRoot), admit, repositoryRoot,
            holder, device, true, profile, clock, (wait ?? CliLease.DefaultWait), Console.Error, null, cancellationToken).GetAwaiter().GetResult();

        _ = Interlocked.Increment(location: ref HeldCount);
        return new Held(lease: lease);
    }
    /// <summary>Holds the heavy lease for a heavy verb's work in this process, unless this process already holds it through
    /// <see cref="Acquire"/>, whose hold the verb's work is part of. Beneath a <c>puck lease heavy</c> (or any ancestor holding
    /// the lease) the acquisition takes the child lease beside the ancestor's and judges its own peak on readings that leave
    /// the ancestor's hold out, so it never waits on itself.</summary>
    /// <param name="repositoryRoot">The checkout whose common Git directory owns the lease.</param>
    /// <param name="verb">The verb, which names the holder.</param>
    /// <param name="profile">The verb's expected peak class, from its own estimate of the work, with the document a
    /// whole-world offline bake reads (<see cref="HostStartProfile.Class"/>).</param>
    /// <param name="wait">The longest the verb waits for the lease and for headroom (its <see cref="WaitOption"/>).</param>
    /// <param name="admit">The shared host admission.</param>
    /// <param name="clock">The acquisition clock.</param>
    /// <param name="cancellationToken">Cancels acquisition.</param>
    /// <returns>The hold to dispose when the verb's work ends, or <see cref="Unheld"/> when this process already holds the
    /// lease.</returns>
    public static IDisposable Hold(string repositoryRoot, string verb, HostStartProfile profile, TimeSpan wait, HostAdmit admit, TimeProvider clock, CancellationToken cancellationToken = default) =>
        ((Volatile.Read(location: ref HeldCount) > 0) ? Unheld : AcquireProfile(admit: admit, cancellationToken: cancellationToken, clock: clock, device: false, holder: verb, profile: profile, repositoryRoot: repositoryRoot, wait: wait));
    /// <summary>Creates a heavy verb's <c>--wait</c> option: the seconds it waits for the heavy lease and host headroom
    /// before it refuses (exit 2), <see cref="CliLease.DefaultWait"/> by default; zero refuses at once when the lease is
    /// held exclusively or the machine has no headroom, as <c>puck lease heavy --wait 0</c> does.</summary>
    /// <returns>The option.</returns>
    public static Option<int> WaitOption() => CliOptions.Count(defaultValue: (int)CliLease.DefaultWait.TotalSeconds, description: "Seconds to wait for the heavy lease and host headroom before refusing (exit 2); zero refuses at once.", minimum: 0, name: "--wait");

    private sealed class Held(CliLease lease) : IDisposable {
        private int m_released;

        public void Dispose() {
            if (Interlocked.Exchange(location1: ref m_released, value: 1) != 0) { return; }
            _ = Interlocked.Decrement(location: ref HeldCount);
            lease.Dispose();
        }
    }
    /// <summary>Gets a hold that holds nothing: what an admission returns when the work it covers is already held or no
    /// admission applies. Disposing it does nothing.</summary>
    public static IDisposable Unheld { get; } = new Nothing();

    private sealed class Nothing : IDisposable {
        public void Dispose() { }
    }
}
