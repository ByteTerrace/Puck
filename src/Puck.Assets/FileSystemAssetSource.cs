namespace Puck.Assets;

/// <summary>An <see cref="IAssetSource"/> backed by the local file system. Paths are resolved by the runtime
/// exactly as supplied; callers are responsible for any base-path or normalization concerns.</summary>
public sealed class FileSystemAssetSource : IAssetSource {
    /// <inheritdoc/>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/>, empty, or whitespace.</exception>
    public bool Exists(string path) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: path);

        return WasmGuestBuild.TryFind(Path.GetFullPath(path), out _, out _) || File.Exists(path: path);
    }
    /// <inheritdoc/>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="FileNotFoundException">No file exists at <paramref name="path"/>.</exception>
    /// <exception cref="IOException">The file cannot be read, or the module at <paramref name="path"/> is built from source
    /// and could not be (<see cref="WasmGuestBuild.GetImage"/>): an environment failure, as an unreadable file is, so a
    /// caller that reports one reports the other.</exception>
    public ReadOnlyMemory<byte> Read(string path, int maximumBytes = int.MaxValue) => ReadBytes(path, maximumBytes);

    /// <summary>Reads an owned array through the same source-backed asset path, without copying its contents.</summary>
    /// <param name="path">Requested asset path.</param>
    /// <param name="maximumBytes">Maximum admitted byte length.</param>
    /// <returns>The asset bytes.</returns>
    /// <exception cref="IOException">As <see cref="Read"/>.</exception>
    public byte[] ReadBytes(string path, int maximumBytes = int.MaxValue) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: path);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);

        bool sourceBacked;
        byte[] derived;

        try {
            sourceBacked = WasmGuestBuild.TryRead(Path.GetFullPath(path), out derived);
        } catch (InvalidOperationException error) {
            throw new IOException(innerException: error, message: error.Message);
        }
        if (sourceBacked) {
            if (derived.Length > maximumBytes) { throw new InvalidDataException($"The asset '{path}' exceeds the {maximumBytes}-byte source limit."); }
            return derived;
        }

        using var stream = File.OpenRead(path: path);

        return (Puck.Confinement.FileContent.ReadAtMost(maximumBytes: maximumBytes, stream: stream)
            ?? throw new InvalidDataException(message: $"The asset '{path}' exceeds the {maximumBytes}-byte source limit."));
    }
}
