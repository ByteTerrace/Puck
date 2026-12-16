using System.Diagnostics.CodeAnalysis;

namespace Puck.Cli.Assemble;

/// <summary>The one leasing policy of every <c>assemble</c> subcommand: its build work (composing and compiling worlds,
/// compiling shading kernels, publishing projects) runs under the machine's heavy lease, admitted as every heavy run is
/// (<see cref="WorldAdmission.HoldHeavy"/>), below normal priority, and each MSBuild child it starts also takes the
/// checkout's build lock (<see cref="CliCheckoutBuildLock"/>, which <see cref="CliProcess"/> takes). A World a subcommand
/// boots afterwards is admitted on its own (<see cref="WorldLaunch"/>), outside the hold.</summary>
public static class AssembleLease {
    /// <summary>Holds the heavy lease for a subcommand's build work, or refuses on one line when it does not come.</summary>
    /// <param name="verb">The subcommand, which names the holder and the refusal.</param>
    /// <param name="waitSeconds">The seconds to wait for the lease and host headroom (<see cref="HeavyLease.WaitOption"/>).</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <param name="hold">The hold, which the subcommand disposes when its build work ends.</param>
    /// <returns><see langword="true"/> when held; otherwise the refusal is written and the subcommand exits
    /// <see cref="CliExit.Refused"/>.</returns>
    public static bool TryHold(string verb, int waitSeconds, CancellationToken cancellationToken, [NotNullWhen(returnValue: true)] out IDisposable? hold) {
        try {
            hold = WorldAdmission.HoldHeavy(cancellationToken: cancellationToken, verb: verb, waitSeconds: waitSeconds);
            return true;
        } catch (Exception exception) when (exception is HostAdmissionRefusedException or TimeoutException) {
            _ = CliExit.Refuse(verb: verb, what: "the heavy lease", why: exception.Message);
            hold = null;
            return false;
        }
    }
}
