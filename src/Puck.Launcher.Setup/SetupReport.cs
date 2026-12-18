using System.IO.Compression;
using Puck.Confinement;
using Puck.Launcher.Release;

namespace Puck.Launcher.Setup;

/// <summary>Collects what a person sends to report a problem: the logs of the last runs, and what the install says about
/// itself. Nothing of the person's saves is in it, and every log line was cleaned as it was written
/// (<see cref="RunLog.Clean"/>).</summary>
public static class SetupReport {
    private static readonly string[] About = [ChannelSubscription.FileName, InstallLayout.StubConfigFileName, $"{InstallLayout.StateDirectoryName}/{InstallLayout.ReleasePolicyFileName}"];

    /// <summary>Writes the report.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="logs">The folder the runs are logged in.</param>
    /// <param name="output">The file to write, or <see langword="null"/> for a new one in the home folder.</param>
    /// <returns>The file and how many logs it holds.</returns>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be written.</exception>
    public static (string Path, int Logs) Write(string installRoot, string logs, string? output) {
        var path = (output ?? Path.Combine(path1: Environment.GetFolderPath(folder: Environment.SpecialFolder.UserProfile), path2: string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"puck-report-{DateTime.Now:yyyy-MM-dd-HHmmss}.zip")));
        var count = 0;

        using var file = new FileStream(access: FileAccess.Write, mode: FileMode.Create, path: path, share: FileShare.None);
        using var archive = new ZipArchive(leaveOpen: false, mode: ZipArchiveMode.Create, stream: file);

        foreach (var log in (Directory.Exists(path: logs) ? Directory.EnumerateFiles(path: logs, searchPattern: ("*" + RunLog.Extension)).Order(comparer: StringComparer.Ordinal) : Enumerable.Empty<string>())) {
            if (Add(archive: archive, name: $"logs/{Path.GetFileName(path: log)}", path: log)) { count++; }
        }
        foreach (var name in About) {
            var about = Path.Combine(path1: installRoot, path2: name);

            // These carry paths of the person's home; a line at a time they are cleaned as the logs are.
            if (TryRead(bytes: out var bytes, path: about)) { Write(archive: archive, bytes: System.Text.Encoding.UTF8.GetBytes(s: string.Join(separator: '\n', values: System.Text.Encoding.UTF8.GetString(bytes: bytes).Split(separator: '\n').Select(selector: RunLog.Clean))), name: $"install/{Path.GetFileName(path: about)}"); }
        }
        return (path, count);
    }

    private static bool Add(ZipArchive archive, string name, string path) {
        if (!TryRead(bytes: out var bytes, path: path)) { return false; }
        Write(archive: archive, bytes: bytes, name: name);
        return true;
    }
    // The run being reported may still be going, so its log is read beside its writer.
    private static bool TryRead(string path, out byte[] bytes) {
        try {
            using var source = new FileStream(access: FileAccess.Read, mode: FileMode.Open, path: path, share: (FileShare.ReadWrite | FileShare.Delete));
            using var buffer = new MemoryStream();

            source.CopyTo(destination: buffer);
            bytes = buffer.ToArray();
            return true;
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            bytes = [];
            return false;
        }
    }
    private static void Write(ZipArchive archive, string name, byte[] bytes) {
        using var entry = archive.CreateEntry(entryName: name).Open();

        entry.Write(buffer: bytes);
    }
}
