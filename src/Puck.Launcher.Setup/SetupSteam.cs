using System.ComponentModel;
using System.Diagnostics;

namespace Puck.Launcher.Setup;

/// <summary>Adds an install to the Steam library where the system offers a command for it: SteamOS ships one, the same its
/// desktop's "Add to Steam" menu runs.</summary>
public static class SetupSteam {
    /// <summary>The command SteamOS ships.</summary>
    public const string Command = "steamos-add-to-steam";

    /// <summary>Returns whether this system has the command.</summary>
    /// <returns><see langword="true"/> on SteamOS.</returns>
    public static bool IsOffered() => (OperatingSystem.IsLinux() && (Environment.GetEnvironmentVariable(variable: "PATH") ?? string.Empty).Split(separator: ':').Append(element: "/usr/bin").Any(predicate: static directory => File.Exists(path: Path.Combine(path1: directory, path2: Command))));
    /// <summary>Asks Steam to add a desktop entry.</summary>
    /// <param name="entry">The entry's path.</param>
    /// <returns>Why Steam was not asked, or <see langword="null"/> when it was. Steam adds the entry on its own and answers
    /// nobody, so the library is the only place that shows it.</returns>
    public static string? Add(string entry) {
        try {
            using var process = Process.Start(startInfo: new ProcessStartInfo(fileName: Command, arguments: [entry]) { UseShellExecute = false });

            if (process is null) { return $"{Command} did not start"; }
            if (!process.WaitForExit(timeout: TimeSpan.FromSeconds(seconds: 30))) { return $"{Command} did not finish"; }
            return ((process.ExitCode == 0) ? null : $"{Command} ended with exit code {process.ExitCode}");
        } catch (Win32Exception exception) {
            return $"{Command} could not be run: {exception.Message}";
        }
    }
}
