namespace Puck.Launcher.Release;

/// <summary>
/// The OPERATIONAL configuration <c>AddSelfUpdate</c> takes as a parameter: channel, release-source endpoint, cache
/// root, check interval, keep-N-versions, and the build-pinned <see cref="TrustAnchor"/> — never parsed from a
/// document itself. Each composition root sources the operational fields from its own durable document (an
/// <c>update</c> section's operational fields, for a game client) and supplies <see cref="TrustAnchor"/> as a
/// composition-root constant, never a synced document field.
/// </summary>
/// <param name="App">The application id this install runs (e.g. <c>puck.world</c>).</param>
/// <param name="Channel">The release channel to track.</param>
/// <param name="CacheRoot">The on-disk root staged versions and update state live under.</param>
/// <param name="TrustAnchor">The release channel's root trust anchor, compiled in at build time.</param>
/// <param name="InstalledVersion">The version this running binary reports itself as, for <c>update.check</c>'s
/// version-monotonicity comparison. An update can advance the on-disk pointer before this process restarts;
/// <see cref="FileUpdateApplier"/> also checks that pointer before activating another version.</param>
/// <param name="CheckInterval">How often the host looks for a release by itself and installs it for its next start
/// (<see cref="SelfUpdateHostedService"/>). <see langword="null"/> or non-positive disables it; <c>update.check</c> and
/// <c>update.apply</c> still work.</param>
/// <param name="KeepVersions">The number of most recently installed versions <see cref="InstallPruner"/> keeps beyond
/// the current version, the rollback target, a pending install's version and every version a live process holds.</param>
/// <param name="InstallId">The 16-byte, hex-encoded rollout-bucketing identity. When <see langword="null"/>, one is minted via <see cref="System.Security.Cryptography.RandomNumberGenerator"/> and persisted at <c>&lt;cacheRoot&gt;/install-id</c> on first use.</param>
/// <param name="ReplayAcceptanceHorizon">The verifier-wide finite replay horizon <c>H</c> — bounds how stale a
/// manifest the verifier considers signature-valid, and defines the sequence-mark epoch length. <see langword="null"/>
/// selects <see cref="AddSelfUpdateDefaults.ReplayAcceptanceHorizon"/>.</param>
/// <param name="Progress">Told how far a download and an install have come, or <see langword="null"/> when nobody
/// watches.</param>
public sealed record UpdateOptions(
    string App,
    string Channel,
    string CacheRoot,
    ReleaseTrustAnchor TrustAnchor,
    string InstalledVersion,
    TimeSpan? CheckInterval = null,
    int KeepVersions = AddSelfUpdateDefaults.KeepVersions,
    string? InstallId = null,
    TimeSpan? ReplayAcceptanceHorizon = null,
    IProgress<UpdateProgress>? Progress = null
);
/// <summary>Default values <c>AddSelfUpdate</c> falls back to when <see cref="UpdateOptions"/> leaves a field unauthored.</summary>
public static class AddSelfUpdateDefaults {
    /// <summary>The default <see cref="UpdateOptions.KeepVersions"/>.</summary>
    public const int KeepVersions = 2;

    /// <summary>How often an installed release looks for the next one when nothing says otherwise: a person who leaves the
    /// game open finds the update at their next start, and a channel hears from each install a few times a day.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(hours: 6);
    /// <summary>The default verifier-wide replay horizon <c>H</c> when <see cref="UpdateOptions.ReplayAcceptanceHorizon"/> is unset.</summary>
    public static readonly TimeSpan ReplayAcceptanceHorizon = TimeSpan.FromDays(days: 30);
}
