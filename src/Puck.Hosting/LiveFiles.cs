namespace Puck.Hosting;

/// <summary>Reads files another process may be writing, replacing or deleting while they are read: lease metadata and a
/// running World's standard error log.</summary>
public static class LiveFiles {
    /// <summary>Reads a file's non-empty lines, each trimmed, without stopping its writer from appending to, replacing or
    /// deleting it.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The lines, or <see langword="null"/> when the file is absent or unreadable.</returns>
    public static string[]? ReadLines(string path) {
        try {
            using var stream = new FileStream(access: FileAccess.Read, mode: FileMode.Open, path: path, share: FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream: stream);

            return reader.ReadToEnd().Split(options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries, separator: '\n');
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) { return null; }
    }
}
