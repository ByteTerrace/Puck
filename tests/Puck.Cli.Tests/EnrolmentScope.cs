using Puck.Abstractions;

namespace Puck.Cli.Tests;

/// <summary>The time a law's scratch checkout may be enrolled for the user running the laws: whatever enrolled it, the law
/// itself or a CLI published inside the checkout (which trusts and records the repository it came from), the enrolment is
/// taken back when the law ends. Dispose it before the checkout is deleted.</summary>
/// <param name="checkout">The scratch checkout's directory, holding its <c>Puck.slnx</c>.</param>
internal sealed class EnrolmentScope(string checkout) : IDisposable {
    /// <summary>Enrolls a scratch checkout for as long as the scope lives.</summary>
    /// <param name="checkout">The scratch checkout's directory, holding its <c>Puck.slnx</c>.</param>
    /// <returns>The scope.</returns>
    public static EnrolmentScope Enroll(string checkout) {
        _ = WorldFolderTrust.Process.Enroll(checkout: checkout);

        return new EnrolmentScope(checkout: checkout);
    }
    /// <inheritdoc/>
    public void Dispose() => WorldFolderTrust.Process.Withdraw(checkout: checkout);
}
