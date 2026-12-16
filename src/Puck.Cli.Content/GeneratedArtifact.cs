using Puck.Abstractions;
using Puck.Confinement;

namespace Puck.Cli;

/// <summary>Writes a generated binary, never reading an existing image as an oracle: the bytes are replaced atomically
/// and the line names the file, its size and its SHA-256.</summary>
public static class GeneratedArtifact {
    /// <summary>Writes one generated binary and reports it on standard output.</summary>
    /// <param name="path">The file, created with its directory if missing.</param>
    /// <param name="bytes">The image.</param>
    /// <param name="verb">The verb narrating the write.</param>
    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be written.</exception>
    public static void Write(string path, byte[] bytes, string verb) {
        var hash = ContentDigest.HexOf(content: bytes);
        var displayPath = CliPaths.ToDisplay(fullPath: Path.GetFullPath(path: path));

        AtomicFile.WriteAllBytes(bytes: bytes, path: path);
        Console.Out.WriteLine(value: $"{verb}: wrote {displayPath} ({bytes.Length} bytes; SHA-256 {hash}).");
    }
}
