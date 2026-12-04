using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Confinement;

namespace Puck.Launcher.Setup;

/// <summary>Lays the launcher a release carries beside the install's release record, and names the command that starts
/// the installed version.</summary>
public static class SetupInstall {
    private const string LauncherDirectoryName = Puck.Launcher.Release.PlayerBuildLayout.LauncherDirectoryName;
    private const string PlayerRecordName = Puck.Launcher.Release.PlayerBuildLayout.RecordName;


    /// <summary>Copies every file of a version's launcher directory
    /// (<see cref="Puck.Launcher.Release.PlayerBuildLayout.LauncherDirectoryName"/>) into the install root, replacing a file
    /// only when its bytes changed (a running stub keeps its image) and carrying its Unix mode, and writes the stub's configuration to start the
    /// version's <paramref name="start"/> executable.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="version">The installed version whose launcher is laid.</param>
    /// <param name="start">The executable, without an extension, the stub starts (<c>Puck.World</c> for a player build).</param>
    /// <exception cref="IOException">The version carries no launcher, or a file cannot be written.</exception>
    public static void LayLauncher(string installRoot, string version, string start) {
        var launcher = Path.Combine(path1: Path.Combine(path1: installRoot, path2: InstallLayout.VersionsDirectoryName, path3: version), path2: LauncherDirectoryName);

        if (!File.Exists(path: Path.Combine(path1: launcher, path2: InstallLayout.ExecutableFileName(name: "Puck.Launcher.Stub")))) {
            throw new IOException(message: $"version {version} carries no {LauncherDirectoryName}/{InstallLayout.ExecutableFileName(name: "Puck.Launcher.Stub")}");
        }
        foreach (var file in Directory.EnumerateFiles(path: launcher)) {
            _ = AtomicFile.CopyIfChanged(destination: Path.Combine(path1: installRoot, path2: Path.GetFileName(path: file)), source: file);
        }
        _ = AtomicFile.WriteAllBytesIfChanged(path: Path.Combine(path1: installRoot, path2: InstallLayout.StubConfigFileName),
            bytes: new StubConfiguration(AppExecutableFileName: InstallLayout.ExecutableFileName(name: start)).Serialize());
    }
    /// <summary>Reads the command line that starts a version through the stub: its world and its prewarmed caches, as
    /// the player build's record names them, relative to the version's directory, where the stub starts it. The player
    /// build always writes <c>world</c> into its record, so a record without one is malformed and names no command.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="version">The installed version.</param>
    /// <param name="command">The command line, or <see langword="null"/> when this returns <see langword="false"/>.</param>
    /// <param name="refusal">Why the version's record names no world, as a clause that follows the version, or <see langword="null"/> when this returns <see langword="true"/>.</param>
    /// <returns>Whether the record named a world to start.</returns>
    public static bool TryStartCommand(string installRoot, string version, [NotNullWhen(returnValue: true)] out string? command, [NotNullWhen(returnValue: false)] out string? refusal) {
        var cache = Puck.Launcher.Release.PlayerBuildLayout.CacheDirectoryName;
        string? world;

        try {
            var record = JsonNode.Parse(utf8Json: File.ReadAllBytes(path: Path.Combine(path1: Path.Combine(path1: installRoot, path2: InstallLayout.VersionsDirectoryName, path3: version), path2: PlayerRecordName)));

            world = (string?)record?["world"];
            cache = ((string?)record?["cacheDirectory"] ?? cache);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) {
            command = null;
            refusal = $"its {PlayerRecordName} cannot be read: {exception.Message}";

            return false;
        }
        if (string.IsNullOrEmpty(value: world)) {
            command = null;
            refusal = $"its {PlayerRecordName} names no world";

            return false;
        }

        refusal = null;
        command = $"\"{Path.Combine(path1: installRoot, path2: InstallLayout.ExecutableFileName(name: "Puck.Launcher.Stub"))}\" --world {world} --cache-dir {cache}";

        return true;
    }
}
