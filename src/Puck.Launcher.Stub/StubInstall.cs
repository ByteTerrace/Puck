using System.Text.Json;
using Puck.Confinement;

namespace Puck.Launcher.Stub;

/// <summary>
/// The stub's own pieces of the install root's layout: where a version's executable lives, and holding the launched
/// version. Its configuration's name and shape are <see cref="InstallLayout.StubConfigFileName"/> and
/// <see cref="StubConfiguration"/>, which an installer writes. Every selection decision belongs to
/// <see cref="InstallTransaction.SelectLaunch"/>; the stub parses no release manifest and references no launcher
/// implementation.
/// </summary>
public static class StubInstall {
    /// <summary>Gets how long the stub waits for the install root's update lease before refusing the launch.</summary>
    public static TimeSpan LeaseWait { get; } = TimeSpan.FromSeconds(seconds: 10);

    /// <summary>Under the caller's transaction, registers the stub as a holder of <c>versions/&lt;version&gt;</c>, so
    /// the launcher's pruner never removes the version the child runs from. Hold it from before the child starts until the
    /// child exits; the stub's exit releases it, a crash included, and the child registers itself as well.</summary>
    /// <param name="root">The held install root.</param>
    /// <param name="version">The version directory the child runs from.</param>
    /// <returns>The held version directory.</returns>
    /// <exception cref="ArgumentException"><paramref name="version"/> is not a single directory name.</exception>
    /// <exception cref="IOException">The version directory is missing, is a link, or is being removed.</exception>
    public static ConfinedDirectory HoldVersion(ConfinedDirectory root, string version) {
        ArgumentNullException.ThrowIfNull(argument: root);
        using var versions = (root.Child(name: InstallLayout.VersionsDirectoryName) ?? throw new DirectoryNotFoundException(message: $"'{InstallLayout.VersionsDirectoryName}' does not exist."));
        var held = (versions.Child(name: version) ?? throw new DirectoryNotFoundException(message: $"'{InstallLayout.VersionsDirectoryName}/{version}' does not exist."));

        if (!held.TryHoldShared()) {
            held.Dispose();
            throw new IOException(message: $"'{InstallLayout.VersionsDirectoryName}/{version}' is being removed.");
        }
        return held;
    }
    /// <summary>Returns whether a version has ever started healthy on this machine.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="version">The version.</param>
    /// <returns><see langword="true"/> when it has, or when the record cannot say: an unknown answer starts nothing again.</returns>
    public static bool HasStarted(string installRoot, string version) {
        try {
            using var transaction = InstallTransaction.Begin(cancellationToken: CancellationToken.None, installRoot: installRoot, timeout: LeaseWait);

            return ((transaction.ReadRecord(version: version) is not { } record) || transaction.IsProven(record: record, version: version));
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidDataException or PlatformNotSupportedException)) {
            return true;
        }
    }
    /// <summary>Reads the commit a version was built from, for the log alone.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="version">The version.</param>
    /// <returns>The commit, or <c>unknown</c>.</returns>
    public static string SourceCommit(string installRoot, string version) {
        try {
            using var record = JsonDocument.Parse(utf8Json: File.ReadAllBytes(path: Path.Combine(path1: VersionDirectory(installRoot: installRoot, version: version), path2: "player.json")));

            return (record.RootElement.GetProperty(propertyName: "commit").GetString() ?? "unknown");
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)) {
            return "unknown";
        }
    }
    /// <summary>Resolves a version's directory.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="version">The version directory name.</param>
    /// <returns>The directory's path.</returns>
    public static string VersionDirectory(string installRoot, string version) =>
        Path.Combine(path1: installRoot, path2: InstallLayout.VersionsDirectoryName, path3: version);
}
