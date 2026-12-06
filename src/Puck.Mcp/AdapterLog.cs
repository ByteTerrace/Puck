using System.Globalization;
using System.Text;

namespace Puck.Mcp;

/// <summary>The local Operator adapter's own event log: activations, refused builds, retired workers and prune passes.
/// Each line goes to standard error, which an MCP client records only while it connects, and is appended to
/// <see cref="FileName"/> in the install root, which the front, its workers and a build's activation share, so
/// <c>puck_adapter</c> can show what the adapter did after the client stopped listening.</summary>
public static class AdapterLog {
    /// <summary>The log's file name, directly under the install root.</summary>
    public const string FileName = "adapter.log";
    // Past this size the next writer moves the file to its one predecessor and starts a new one, so the log holds between
    // one and two of these.
    private const long RotateBytes = (512 * 1024);
    private static readonly Lock Gate = new();
    private static string? LogPath;

    /// <summary>Gets the log's full path, or <see langword="null"/> before <see cref="Configure"/> names an install root.</summary>
    public static string? Path => LogPath;

    /// <summary>Names the install root the log is kept in.</summary>
    /// <param name="installRoot">The install root.</param>
    public static void Configure(string installRoot) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: installRoot);
        LogPath = System.IO.Path.Combine(path1: installRoot, path2: FileName);
    }
    /// <summary>Writes one event line to standard error and, once configured, appends it to the log stamped with the UTC
    /// time and this process's id. A log that cannot be written loses the line and nothing else.</summary>
    /// <param name="line">The event.</param>
    public static void Write(string line) {
        Console.Error.WriteLine(value: line);
        if (LogPath is not { } path) { return; }

        var stamped = string.Create(provider: CultureInfo.InvariantCulture, handler: $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} {Environment.ProcessId} {line}{Environment.NewLine}");

        lock (Gate) {
            try {
                if (File.Exists(path: path) && (new FileInfo(fileName: path).Length > RotateBytes)) {
                    File.Move(destFileName: (path + ".1"), overwrite: true, sourceFileName: path);
                }
                using var stream = new FileStream(access: FileAccess.Write, mode: FileMode.Append, path: path, share: (FileShare.ReadWrite | FileShare.Delete));
                var bytes = Encoding.UTF8.GetBytes(s: stamped);

                stream.Write(buffer: bytes, count: bytes.Length, offset: 0);
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                // Another process rotating or holding the file wins; the line still reached standard error.
            }
        }
    }
    /// <summary>Returns the newest lines of the log, oldest first.</summary>
    /// <param name="count">The most lines to return.</param>
    /// <returns>The lines, or an empty list when the log is unconfigured, absent or unreadable.</returns>
    public static IReadOnlyList<string> Recent(int count) {
        if ((LogPath is not { } path) || (count <= 0)) { return []; }
        try {
            using var stream = new FileStream(access: FileAccess.Read, mode: FileMode.Open, path: path, share: (FileShare.ReadWrite | FileShare.Delete));
            using var reader = new StreamReader(stream: stream, encoding: Encoding.UTF8);
            var lines = new Queue<string>(capacity: count);

            while (reader.ReadLine() is { } line) {
                if (lines.Count == count) { _ = lines.Dequeue(); }
                lines.Enqueue(item: line);
            }
            return [.. lines];
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            return [];
        }
    }
}
