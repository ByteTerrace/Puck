using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Enumeration;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>One file as a state of the tree holds it.</summary>
/// <param name="Path">The file's full path.</param>
/// <param name="Digest">The digest of its bytes.</param>
/// <param name="Content">Its bytes.</param>
public sealed record CodeFile(string Path, Sha256Digest Digest, byte[] Content) {
    private long m_verifiedUtcTicks;

    internal long Length { get; init; } = -1;
    internal long VerifiedUtcTicks => Volatile.Read(location: ref m_verifiedUtcTicks);
    internal long WrittenTicks { get; init; }

    internal void MarkVerified(long utcTicks) => Volatile.Write(location: ref m_verifiedUtcTicks, value: utcTicks);

    public bool Equals(CodeFile? other) =>
        (ReferenceEquals(objA: this, objB: other) ||
        ((other is not null) && (Path == other.Path) && (Digest == other.Digest) && ReferenceEquals(objA: Content, objB: other.Content)));
    public override int GetHashCode() => HashCode.Combine(value1: Path, value2: Digest);
}
/// <summary>The tree kept changing while it was read, so no one state of it can be answered for.</summary>
public sealed class CodeTreeChangingException(string message) : IOException(message: message);
/// <summary>
/// One state of a source tree: the bytes of every C# and MSBuild file under a root, and of the files named beside them.
/// <para>
/// Every read takes every file's bytes, so a change never hides behind a kept timestamp. The tree is listed before and after
/// the files are read, and a listing that differs, or a checkout git is rewriting, starts the read again: the files of one
/// state stood on disk together at one moment, and no answer mixes two.
/// </para>
/// </summary>
public sealed class CodeTree {
    // How long a tree may keep changing before the read gives up: longer than a branch switch takes.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(seconds: 20);
    // Files written within this window of a previous read are re-hashed even when length and mtime match (git/NTFS/ext4 racy-clean guard).
    private static readonly long RacyWindowTicks = TimeSpan.FromSeconds(seconds: 2).Ticks;
    private static readonly HashSet<string> Extensions = new(collection: [".cs", ".csproj", ".editorconfig", ".globalconfig", ".props", ".rsp", ".sln", ".slnx", ".targets"], comparer: StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Names = new(collection: ["global.json", "nuget.config"], comparer: StringComparer.OrdinalIgnoreCase);

    private readonly Lazy<string> m_state;

    private CodeTree(string root, Dictionary<string, CodeFile> files, string? commit) {
        Commit = commit;
        Files = files;
        Root = root;
        m_state = new Lazy<string>(valueFactory: () => {
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(hashAlgorithm: System.Security.Cryptography.HashAlgorithmName.SHA256);
            var digest = new byte[Sha256Digest.SizeInBytes];

            foreach (var file in Files.Values.Where(predicate: static file => !ProjectFactsLoader.Wrote(path: file.Path)).OrderBy(comparer: StringComparer.Ordinal, keySelector: static file => file.Path)) {
                file.Digest.CopyTo(destination: digest);
                hash.AppendData(data: System.Text.Encoding.UTF8.GetBytes(s: CliPaths.ToDisplay(fullPath: file.Path, relativeTo: Root)));
                hash.AppendData(data: digest);
            }
            return Convert.ToHexStringLower(inArray: hash.GetHashAndReset())[..12];
        });
    }

    /// <summary>Gets the commit that was checked out during the read, if known.</summary>
    public string? Commit { get; }
    /// <summary>Gets every file of the state, by full path.</summary>
    public IReadOnlyDictionary<string, CodeFile> Files { get; }
    /// <summary>Gets the directory the state was read under.</summary>
    public string Root { get; }
    /// <summary>Gets the state's name: equal names mean the same files with the same bytes. What reading the projects wrote
    /// is no part of it, as it follows from the rest and can name the commit it was written at.</summary>
    public string State => m_state.Value;

    /// <summary>Whether a walk of a tree leaves a directory out: build output, package folders and dot directories, which no
    /// project's default items enter.</summary>
    public static bool Skips(ReadOnlySpan<char> directory) => (
        directory.StartsWith(value: '.') ||
        directory.Equals(comparisonType: StringComparison.OrdinalIgnoreCase, other: "bin") ||
        directory.Equals(comparisonType: StringComparison.OrdinalIgnoreCase, other: "obj") ||
        directory.Equals(comparisonType: StringComparison.OrdinalIgnoreCase, other: "node_modules")
    );
    /// <summary>Reads one state of the tree.</summary>
    /// <param name="root">The directory to read.</param>
    /// <param name="named">Full paths read beside the walk: files it leaves out or that lie elsewhere. One that does not
    /// exist is absent from the state.</param>
    /// <param name="walk">Whether to read every file under <paramref name="root"/>, or the named ones alone.</param>
    /// <param name="previous">A file as an earlier state held it, which the new one shares while its bytes are the
    /// same.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="previousCommit">The commit of the tree <paramref name="previous"/> came from, when known; when it matches
    /// the current commit and a file's size and write time are unchanged outside the racy window, it is reused without hashing.</param>
    /// <returns>The state.</returns>
    /// <exception cref="CodeTreeChangingException">The tree changed under every attempt.</exception>
    public static async Task<CodeTree> ReadAsync(string root, IReadOnlyCollection<string> named, bool walk, Func<string, CodeFile?> previous, CancellationToken cancellationToken, string? previousCommit = null) {
        var started = TimeProvider.System.GetTimestamp();
        var delay = TimeSpan.FromMilliseconds(milliseconds: 25);
        var indexLock = ((GitDirectory(start: root) is { } git) ? Path.Combine(path1: git, path2: "index.lock") : null);

        while (true) {
            cancellationToken.ThrowIfCancellationRequested();
            var late = (TimeProvider.System.GetElapsedTime(startingTimestamp: started) >= Patience);
            // Git holds its index lock while it rewrites the tree. A lock a killed git left behind outlives the patience, and
            // the listings alone then say whether the tree stands still.
            var rewriting = (!late && (indexLock is not null) && File.Exists(path: indexLock));
            var blocked = (rewriting ? "git is rewriting it" : null);

            if (!rewriting) {
                var commit = GitHead.Of(start: root);
                var readStartedUtcTicks = TimeProvider.System.GetUtcNow().Ticks;
                var trustStat = ((previousCommit is not null) && (commit == previousCommit));
                var before = List(named: named, root: (walk ? root : null));

                if (TryRead(blocked: out blocked, files: out var files, listing: before, previous: previous, readStartedUtcTicks: readStartedUtcTicks, trustStat: trustStat) &&
                    Same(left: before, right: List(named: named, root: (walk ? root : null))) &&
                    ((indexLock is null) || late || !File.Exists(path: indexLock)) && (commit == GitHead.Of(start: root))) {
                    return new CodeTree(commit: commit, files: files, root: root);
                }
            }
            if (late) {
                throw new CodeTreeChangingException(message: $"{CliPaths.ToDisplay(fullPath: root)} kept changing for {Patience.TotalSeconds:0} seconds while it was read ({(blocked ?? "files are still being written")}). Run the command again once it stands still.");
            }
            await Task.Delay(cancellationToken: cancellationToken, delay: delay).ConfigureAwait(continueOnCapturedContext: false);
            delay = TimeSpan.FromTicks(value: Math.Min(val1: TimeSpan.FromMilliseconds(milliseconds: 500).Ticks, val2: (delay.Ticks * 2)));
        }
    }
    /// <summary>Finds the git directory of the checkout holding a directory: a linked worktree's own, not the one it shares.</summary>
    /// <param name="start">The directory to start from.</param>
    /// <returns>Its full path, or <see langword="null"/> outside a checkout.</returns>
    public static string? GitDirectory(string start) {
        if (CheckoutOf(start: start) is not { } checkout) { return null; }
        var entry = Path.Combine(path1: checkout, path2: ".git");

        if (Directory.Exists(path: entry)) { return entry; }
        var link = File.ReadAllText(path: entry).Trim();

        return (link.StartsWith(comparisonType: StringComparison.Ordinal, value: "gitdir:")
            ? Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(basePath: checkout, path: link["gitdir:".Length..].Trim()))
            : null);
    }
    /// <summary>Finds the nearest directory at or above another that has its own git entry.</summary>
    /// <param name="start">The directory to start from.</param>
    /// <returns>Its full path, or <see langword="null"/>.</returns>
    public static string? CheckoutOf(string start) =>
        RepositoryPaths.Ascend(probe: static directory => (CliGit.HasOwnGitEntry(repositoryRoot: directory.FullName) ? directory.FullName : null), start: start);

    // Every file the state holds, with what a listing says of it.
    private static Dictionary<string, (long Written, long Length)> List(string? root, IReadOnlyCollection<string> named) {
        var found = new ConcurrentBag<(string Path, long Written, long Length)>();

        if (root is not null) { Walk(directory: root); }

        var listing = new Dictionary<string, (long, long)>(capacity: (found.Count + named.Count), comparer: PuckPaths.Comparer);

        foreach (var (path, written, length) in found) { listing[path] = (written, length); }
        if (named.Count > 64) {
            var namedFound = new ConcurrentBag<(string Path, long Written, long Length)>();

            _ = Parallel.ForEach(body: path => {
                if (!listing.ContainsKey(key: path) && (new FileInfo(fileName: path) is { Exists: true } file)) {
                    namedFound.Add(item: (path, file.LastWriteTimeUtc.Ticks, file.Length));
                }
            }, source: named);
            foreach (var (path, written, length) in namedFound) { listing[path] = (written, length); }
        } else {
            foreach (var path in named) {
                if (!listing.ContainsKey(key: path) && (new FileInfo(fileName: path) is { Exists: true } file)) { listing[path] = (file.LastWriteTimeUtc.Ticks, file.Length); }
            }
        }
        return listing;

        void Walk(string directory) {
            var children = new List<string>();

            try {
                foreach (var (path, isDirectory, written, length) in new FileSystemEnumerable<(string Path, bool IsDirectory, long Written, long Length)>(
                    directory: directory,
                    options: new EnumerationOptions { AttributesToSkip = 0 },
                    transform: static (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.IsDirectory, entry.LastWriteTimeUtc.UtcTicks, (entry.IsDirectory ? 0 : entry.Length))
                ) {
                    // A directory link is never followed: one pointing into the tree would list its files twice.
                    ShouldIncludePredicate = static (ref FileSystemEntry entry) => (entry.IsDirectory
                        ? (!Skips(directory: entry.FileName) && ((entry.Attributes & FileAttributes.ReparsePoint) == 0))
                        : IsInput(name: entry.FileName)),
                }) {
                    if (isDirectory) { children.Add(item: path); } else { found.Add(item: (path, written, length)); }
                }
            } catch (DirectoryNotFoundException) {
                // Removed since its parent was listed: the second listing differs, and the read starts again.
            }
            _ = Parallel.ForEach(body: Walk, source: children);
        }
    }
    private static bool IsInput(ReadOnlySpan<char> name) => (
        Extensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(item: Path.GetExtension(path: name)) ||
        Names.GetAlternateLookup<ReadOnlySpan<char>>().Contains(item: name)
    );
    private static bool Same(Dictionary<string, (long Written, long Length)> left, Dictionary<string, (long Written, long Length)> right) =>
        ((left.Count == right.Count) && left.All(predicate: pair => (right.TryGetValue(key: pair.Key, value: out var entry) && (entry == pair.Value))));
    private static bool TryRead(Dictionary<string, (long Written, long Length)> listing, Func<string, CodeFile?> previous, long readStartedUtcTicks, bool trustStat, out Dictionary<string, CodeFile> files, out string? blocked) {
        var read = new ConcurrentDictionary<string, CodeFile>(comparer: PuckPaths.Comparer);
        string? failure = null;
        UnauthorizedAccessException? denied = null;

        _ = Parallel.ForEach(body: (pair, state) => {
            var (path, (written, length)) = pair;
            var prev = previous(arg: path);

            if (trustStat && (prev is not null) && (prev.Length == length) && (prev.WrittenTicks == written) &&
                (prev.VerifiedUtcTicks > 0) && (written < (prev.VerifiedUtcTicks - RacyWindowTicks)) && (written <= readStartedUtcTicks)) {
                read[path] = prev;
                return;
            }
            try {
                read[path] = Read(length: length, path: path, previous: prev, readStartedUtcTicks: readStartedUtcTicks, written: written);
            } catch (UnauthorizedAccessException exception) {
                denied = new UnauthorizedAccessException(message: $"cannot read {path}: {exception.Message}", inner: exception);
                state.Stop();
            } catch (IOException exception) {
                // Deleted or held since it was listed: the caller reads the tree again.
                failure = exception.Message;
                state.Stop();
            }
        }, source: listing);
        if (denied is not null) { throw denied; }
        blocked = failure;
        files = ((failure is null) ? new Dictionary<string, CodeFile>(collection: read, comparer: PuckPaths.Comparer) : []);
        return (failure is null);
    }
    private static CodeFile Read(string path, CodeFile? previous, long written, long length, long readStartedUtcTicks) {
        using var handle = File.OpenHandle(mode: FileMode.Open, options: FileOptions.SequentialScan, path: path, share: FileShare.ReadWrite | FileShare.Delete);
        var actualLength = RandomAccess.GetLength(handle: handle);
        var buffer = ArrayPool<byte>.Shared.Rent(minimumLength: ((int)Math.Max(val1: 1, val2: checked((actualLength + 1)))));

        try {
            var total = 0;

            while (true) {
                var count = RandomAccess.Read(buffer: buffer.AsSpan(start: total), fileOffset: total, handle: handle);

                if (count == 0) { break; }
                total += count;
                if (total == buffer.Length) {
                    var larger = ArrayPool<byte>.Shared.Rent(minimumLength: checked((buffer.Length * 2)));

                    buffer.AsSpan().CopyTo(destination: larger);
                    ArrayPool<byte>.Shared.Return(array: buffer);
                    buffer = larger;
                }
            }
            var digest = Sha256Digest.Compute(content: buffer.AsSpan(length: total, start: 0));

            if ((previous is not null) && (previous.Digest == digest)) {
                if ((previous.Length == length) && (previous.WrittenTicks == written)) {
                    previous.MarkVerified(utcTicks: readStartedUtcTicks);
                    return previous;
                }
                var touched = new CodeFile(Content: previous.Content, Digest: digest, Path: path) { Length = length, WrittenTicks = written };

                touched.MarkVerified(utcTicks: readStartedUtcTicks);
                return touched;
            }
            // Restore assets only contribute their digest to staleness checks; never retain ~15 MiB of unused JSON bytes.
            var keepBytes = !(Path.GetFileName(path: path).Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: "project.assets.json") &&
                PuckPaths.Slashed(path: path).Contains(comparisonType: StringComparison.OrdinalIgnoreCase, value: "/obj/"));
            var created = new CodeFile(Content: (keepBytes ? buffer.AsSpan(length: total, start: 0).ToArray() : []), Digest: digest, Path: path) {
                Length = length,
                WrittenTicks = written,
            };

            created.MarkVerified(utcTicks: readStartedUtcTicks);
            return created;
        } finally {
            ArrayPool<byte>.Shared.Return(array: buffer);
        }
    }

    // Resolves directory links and file links on the way to a path, so a path reached through one stands for its target.
    internal sealed class RealPaths {
        private readonly ConcurrentDictionary<string, string> m_directories = new(comparer: PuckPaths.Comparer);
        private readonly ConcurrentDictionary<string, string> m_files = new(comparer: PuckPaths.Comparer);

        public string Of(string path) => m_files.GetOrAdd(key: path, valueFactory: candidate => {
            var parent = Path.GetDirectoryName(path: candidate);
            var place = ((parent is { Length: > 0 }) ? Path.Combine(path1: Directory(path: parent), path2: Path.GetFileName(path: candidate)) : candidate);

            return Target(info: new FileInfo(fileName: place));
        });
        public string Directory(string path) {
            if (m_directories.TryGetValue(key: path, value: out var known)) { return known; }
            var real = ((Path.GetDirectoryName(path: path) is { } parent)
                ? Target(info: new DirectoryInfo(path: Path.Combine(path1: Directory(path: parent), path2: Path.GetFileName(path: path))))
                : path);

            return m_directories[path] = real;
        }

        private static string Target(FileSystemInfo info) {
            try {
                return ((info.Exists && ((info.Attributes & FileAttributes.ReparsePoint) != 0)) ? (info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? info.FullName) : info.FullName);
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                return info.FullName;
            }
        }
    }
}
