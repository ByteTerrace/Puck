using Puck.Abstractions;

namespace Puck.Cli;

/// <summary>
/// One build a run is using, held against pruning until it is disposed.
/// </summary>
/// <param name="Path">The full path of the entry assembly inside the build.</param>
/// <param name="Key">The source-state key the build was made for.</param>
/// <param name="Reused">Whether an earlier run built it, so this run built nothing.</param>
/// <param name="Lease">The open lease file that keeps a pruning run from deleting the build while this run holds
/// it; the artifact owns it.</param>
public sealed record BuildArtifact(string Path, string Key, bool Reused, FileStream Lease) : IDisposable {
    /// <summary>Releases the lease; the build stays in the store for later runs.</summary>
    public void Dispose() => Lease.Dispose();
}
/// <summary>The read-only part of the store, shared with the native puck launcher.</summary>
public sealed partial class BuildArtifactStore(string root, int capacity = BuildArtifactStore.KeepCount) {
    public const int KeepCount = 4;
    private const string BuildInfix = ".build-";
    private const string EntrySuffix = ".entry";
    private readonly int m_capacity = capacity;
    public string Root { get; } = Path.GetFullPath(path: root);

    private string Sibling(string key, string suffix) => Path.Combine(path1: Root, path2: $"{key}{suffix}");

    // The published build directory of a key, or null when the key has none. Publish and pruning change entries only under
    // the store lock, and an entry is replaced atomically, so a read sees one entry whole.
    private string? PublishedDirectory(string key) {
        string name;

        try {
            name = File.ReadAllText(path: Sibling(
                key: key,
                suffix: EntrySuffix
            )).Trim();
        } catch (Exception exception) when ((exception is FileNotFoundException or DirectoryNotFoundException)) {
            return null;
        }

        var directory = Path.Combine(
            path1: Root,
            path2: name
        );

        return ((name.StartsWith(comparisonType: StringComparison.Ordinal, value: $"{key}{BuildInfix}") &&
            string.Equals(a: Path.GetFileName(path: directory), b: name, comparisonType: StringComparison.Ordinal) &&
            Directory.Exists(path: directory))
            ? directory
            : null);
    }

    /// <summary>Reads a published build without creating a lock file, updating recency or pruning. The shared
    /// lease excludes eviction before reading the atomic entry. A racing eviction or first publish is a miss.</summary>
    public BuildArtifact? OpenPublished(string key, string artifactName) {
        var path = Sibling(key: key, suffix: ".lease");

        if (!File.Exists(path: path)) { return null; }
        FileStream lease;

        try {
            lease = new FileStream(path: path, access: FileAccess.Read, mode: FileMode.Open, share: FileShare.ReadWrite);
        } catch (IOException error) when ((error is FileNotFoundException or DirectoryNotFoundException) || FileLock.IsContention(exception: error)) {
            return null;
        }

        try {
            if ((PublishedDirectory(key: key) is { } directory) && File.Exists(path: Path.Combine(path1: directory, path2: artifactName))) {
                return new BuildArtifact(Key: key, Lease: lease, Path: Path.Combine(path1: directory, path2: artifactName), Reused: true);
            }
        } catch {
            lease.Dispose();
            throw;
        }
        lease.Dispose();
        return null;
    }
}
