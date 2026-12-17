using NuGet.Versioning;

namespace Puck.Launcher.Release;

/// <summary>Orders release versions by semantic-version precedence, through the package NuGet itself orders versions with:
/// numbers as numbers, a release above its own prereleases, a prerelease's dotted identifiers one by one (<c>beta.9</c>
/// below <c>beta.10</c>), letter case and <c>+build</c> metadata ignored.</summary>
public static class ReleaseVersion {
    /// <summary>Reports whether a name is a version this order places. A release's own version and its
    /// <see cref="ReleaseManifest.MinimumSupported"/> must be one.</summary>
    /// <param name="version">The name.</param>
    /// <returns><see langword="true"/> when the name has an order.</returns>
    public static bool IsOrdered(string? version) => NuGetVersion.TryParse(value: version, version: out _);
    /// <summary>Compares two versions. A name such as <c>canary</c> has no order, so the install's release record never
    /// retires a revocation of it or installs it over another version.</summary>
    /// <param name="left">The first version.</param>
    /// <param name="right">The second version.</param>
    /// <returns>Negative when <paramref name="left"/> precedes <paramref name="right"/>, zero when they carry equal
    /// precedence, positive when it follows, or <see langword="null"/> when either has no order.</returns>
    public static int? TryCompare(string left, string right) =>
        ((NuGetVersion.TryParse(value: left, version: out var first) && NuGetVersion.TryParse(value: right, version: out var second))
            ? VersionComparer.VersionRelease.Compare(x: first, y: second)
            : null);
    /// <summary>Whether <paramref name="left"/> carries strictly greater precedence than <paramref name="right"/>; a name
    /// with no order never does.</summary>
    /// <param name="left">The first version.</param>
    /// <param name="right">The second version.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool IsStrictlyGreaterThan(string left, string right) => (TryCompare(left: left, right: right) is > 0);
}
