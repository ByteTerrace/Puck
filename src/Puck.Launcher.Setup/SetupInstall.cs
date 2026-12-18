using System.Text.Json;
using Puck.Confinement;
using Puck.Launcher.Release;

namespace Puck.Launcher.Setup;

/// <summary>Lays the launcher a release carries beside the install's release record, and takes an install away
/// again.</summary>
public static class SetupInstall {
    private const string StubName = "Puck.Launcher.Stub";

    /// <summary>Returns the stub an install is started with.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <returns>The executable's path.</returns>
    public static string StubOf(string installRoot) => Path.Combine(path1: installRoot, path2: InstallLayout.ExecutableFileName(name: StubName));
    /// <summary>Returns the installer an install keeps of its own.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <returns>The executable's path.</returns>
    public static string InstallerOf(string installRoot) => Path.Combine(path1: installRoot, path2: InstallLayout.ExecutableFileName(name: "Puck.Launcher.Setup"));
    /// <summary>Copies every file of a version's launcher directory (<see cref="PlayerBuildLayout.LauncherDirectoryName"/>) into
    /// the install root, replacing a file only when its bytes changed (a running stub keeps its image) and carrying its
    /// Unix mode, and writes the stub's configuration.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="version">The installed version whose launcher is laid.</param>
    /// <param name="configuration">The stub's configuration.</param>
    /// <exception cref="IOException">The version carries no launcher, or a file cannot be written.</exception>
    public static void LayLauncher(string installRoot, string version, StubConfiguration configuration) {
        ArgumentNullException.ThrowIfNull(argument: configuration);
        var launcher = Path.Combine(path1: Path.Combine(path1: installRoot, path2: InstallLayout.VersionsDirectoryName, path3: version), path2: PlayerBuildLayout.LauncherDirectoryName);

        if (!File.Exists(path: Path.Combine(path1: launcher, path2: InstallLayout.ExecutableFileName(name: StubName)))) {
            throw new IOException(message: $"version {version} carries no {PlayerBuildLayout.LauncherDirectoryName}/{InstallLayout.ExecutableFileName(name: StubName)}");
        }
        foreach (var file in Directory.EnumerateFiles(path: launcher)) {
            _ = AtomicFile.CopyIfChanged(destination: Path.Combine(path1: installRoot, path2: Path.GetFileName(path: file)), source: file);
        }
        _ = AtomicFile.WriteAllBytesIfChanged(bytes: configuration.Serialize(), path: Path.Combine(path1: installRoot, path2: InstallLayout.StubConfigFileName));
    }
    /// <summary>Returns the stub's configuration for an install: the one it has, whose folders never move under the person's
    /// saves, or a new one.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="channel">The channel the install follows.</param>
    /// <param name="start">The executable, without an extension, the stub starts.</param>
    /// <param name="data">The folder named for saves and logs, or <see langword="null"/> for the per-user Puck folder.</param>
    /// <returns>The configuration. An install of another program than a player's keeps neither saves nor logs.</returns>
    public static StubConfiguration Configure(string installRoot, string channel, string start, string? data) {
        var player = string.Equals(a: start, b: SetupArguments.DefaultStart, comparisonType: StringComparison.Ordinal);
        var laid = ReadConfiguration(installRoot: installRoot);

        return new StubConfiguration(
            AppExecutableFileName: InstallLayout.ExecutableFileName(name: start),
            CachesDirectory: (laid?.CachesDirectory ?? (player ? PlayerBuildLayout.CachesDirectory(channel: channel, data: data) : null)),
            LogsDirectory: (laid?.LogsDirectory ?? (player ? PlayerBuildLayout.RunLogsDirectory(channel: channel, data: data) : null)),
            SavesDirectory: (laid?.SavesDirectory ?? (player ? PlayerBuildLayout.SavesDirectory(channel: channel, data: data) : null))
        );
    }
    /// <summary>Reads an install's stub configuration.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <returns>The configuration, or <see langword="null"/> when the root holds none that reads.</returns>
    public static StubConfiguration? ReadConfiguration(string installRoot) {
        try {
            return StubConfiguration.Load(installRoot: installRoot);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or JsonException)) {
            return null;
        }
    }
    /// <summary>Removes an install root whole: every version, the launcher, the downloads and the record. The saves and logs
    /// stand outside it and stay. The subscription goes last, so a removal cut off halfway is finished by running it
    /// again.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <returns>Why the install was left as it is, or <see langword="null"/> when it is gone.</returns>
    public static string? Remove(string installRoot) {
        var subscription = Path.Combine(path1: installRoot, path2: ChannelSubscription.FileName);

        if (!File.Exists(path: subscription)) { return $"{installRoot} holds no Puck install"; }
        EndRunning(installRoot: installRoot);
        using (var transaction = InstallTransaction.TryBegin(installRoot: installRoot)) {
            if (transaction is null) { return "Puck is starting or updating; try again in a moment"; }
            using var versions = transaction.Root.Child(name: InstallLayout.VersionsDirectoryName);

            foreach (var entry in (versions?.Entries() ?? []).Where(predicate: static entry => (entry.Kind == ConfinedEntryKind.Directory))) {
                using var free = versions!.TryOpenChildForRemoval(name: entry.Name);

                if (free is null) { return $"Puck {entry.Name} is still running; close it first"; }
            }
        }
        StepAside(installRoot: installRoot);
        using (var root = (ConfinedDirectory.OpenAnchor(create: false, path: installRoot) ?? throw new DirectoryNotFoundException(message: $"{installRoot} is gone"))) {
            foreach (var entry in root.Entries().Where(predicate: static entry => !string.Equals(a: entry.Name, b: ChannelSubscription.FileName, comparisonType: FileSystemCase.Comparison))) {
                _ = root.DeleteChild(name: entry.Name);
            }
            _ = root.DeleteChild(name: ChannelSubscription.FileName);
        }
        Directory.Delete(path: installRoot);
        return null;
    }

    // Uninstalling is the person's word that the game should end too: every program running from the install (the launcher
    // and the game it started, never this installer) is asked to end as a closed session would, and ended ten seconds on.
    private static void EndRunning(string installRoot) {
        var root = (Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: installRoot)) + Path.DirectorySeparatorChar);
        var running = new List<System.Diagnostics.Process>();

        foreach (var process in System.Diagnostics.Process.GetProcesses()) {
            string? image;

            try {
                image = ((process.Id == Environment.ProcessId) ? null : process.MainModule?.FileName);
            } catch (Exception exception) when ((exception is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)) {
                image = null;
            }
            if ((image is not null) && image.StartsWith(comparisonType: (OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal), value: root)) { running.Add(item: process); } else { process.Dispose(); }
        }
        try {
            if (running.Count == 0) { return; }
            if (!OperatingSystem.IsWindows()) {
                // The launcher passes the request on to the game, which closes as it would when its session ends.
                using var asked = System.Diagnostics.Process.Start(startInfo: new System.Diagnostics.ProcessStartInfo(arguments: ["-TERM", .. running.Select(selector: static process => process.Id.ToString(provider: System.Globalization.CultureInfo.InvariantCulture))], fileName: "kill") { UseShellExecute = false });

                _ = asked?.WaitForExit(timeout: TimeSpan.FromSeconds(seconds: 5));
            }
            foreach (var process in running) {
                try {
                    if (OperatingSystem.IsWindows() || !process.WaitForExit(timeout: TimeSpan.FromSeconds(seconds: 10))) { process.Kill(entireProcessTree: true); }
                    _ = process.WaitForExit(timeout: TimeSpan.FromSeconds(seconds: 10));
                } catch (Exception exception) when ((exception is System.ComponentModel.Win32Exception or InvalidOperationException)) {
                    // It ended meanwhile.
                }
            }
        } finally {
            foreach (var process in running) { process.Dispose(); }
        }
    }
    // Windows deletes no running program, and the installer an install keeps is the one its owner runs to remove it. A
    // running program can still be renamed, so it leaves the root first; a detached command deletes it once this process
    // has ended.
    private static void StepAside(string installRoot) {
        if (!OperatingSystem.IsWindows() || (Environment.ProcessPath is not { } own) ||
            !string.Equals(a: Path.GetDirectoryName(path: own), b: Path.TrimEndingDirectorySeparator(path: installRoot), comparisonType: StringComparison.OrdinalIgnoreCase)) {
            return;
        }
        var aside = Path.Combine(path1: Path.GetDirectoryName(path: installRoot)!, path2: $"puck-setup-{Environment.ProcessId}.removed.exe");

        File.Move(destFileName: aside, overwrite: true, sourceFileName: own);
        var start = new System.Diagnostics.ProcessStartInfo(fileName: Path.Combine(path1: Environment.SystemDirectory, path2: "cmd.exe")) {
            // cmd reads its own quoting, not the runtime's: the whole command stands between one outer pair.
            Arguments = $"/d /c \"for /l %i in (1,1,60) do (del /f /q \"{aside}\" 2>nul & if not exist \"{aside}\" exit & ping -n 2 127.0.0.1 >nul)\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Environment.SystemDirectory,
        };

        using var _ = System.Diagnostics.Process.Start(startInfo: start);
    }
}
