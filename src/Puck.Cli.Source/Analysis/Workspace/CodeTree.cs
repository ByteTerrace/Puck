using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Enumeration;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>One file as a state of the tree holds it.</summary>
/// <param name="Path">The file's full path.</param>
/// <param name="Digest">The digest of its bytes.</param>
/// <param name="Content">Its bytes.</param>
public sealed record CodeFile(string Path, Sha256Digest Digest, byte[] Content);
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
    /// <returns>The state.</returns>
    /// <exception cref="CodeTreeChangingException">The tree changed under every attempt.</exception>
    public static async Task<CodeTree> ReadAsync(string root, IReadOnlyCollection<string> named, bool walk, Func<string, CodeFile?> previous, CancellationToken cancellationToken) {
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
                var before = List(named: named, root: (walk ? root : null));

                if (TryRead(blocked: out blocked, files: out var files, listing: before, previous: previous) &&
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
        foreach (var path in named) {
            if (!listing.ContainsKey(key: path) && (new FileInfo(fileName: path) is { Exists: true } file)) { listing[path] = (file.LastWriteTimeUtc.Ticks, file.Length); }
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
    private static bool TryRead(Dictionary<string, (long Written, long Length)> listing, Func<string, CodeFile?> previous, out Dictionary<string, CodeFile> files, out string? blocked) {
        var read = new ConcurrentDictionary<string, CodeFile>(comparer: PuckPaths.Comparer);
        string? failure = null;
        UnauthorizedAccessException? denied = null;

        _ = Parallel.ForEach(body: (path, state) => {
            try {
                read[path] = Read(path: path, previous: previous(arg: path));
            } catch (UnauthorizedAccessException exception) {
                denied = new UnauthorizedAccessException(message: $"cannot read {path}: {exception.Message}", inner: exception);
                state.Stop();
            } catch (IOException exception) {
                // Deleted or held since it was listed: the caller reads the tree again.
                failure = exception.Message;
                state.Stop();
            }
        }, source: listing.Keys);
        if (denied is not null) { throw denied; }
        blocked = failure;
        files = ((failure is null) ? new Dictionary<string, CodeFile>(collection: read, comparer: PuckPaths.Comparer) : []);
        return (failure is null);
    }
    private static CodeFile Read(string path, CodeFile? previous) {
        using var handle = File.OpenHandle(mode: FileMode.Open, options: FileOptions.SequentialScan, path: path, share: FileShare.ReadWrite | FileShare.Delete);
        var buffer = ArrayPool<byte>.Shared.Rent(minimumLength: ((int)Math.Max(val1: 1, val2: checked((RandomAccess.GetLength(handle: handle) + 1)))));

        try {
            var length = 0;

            while (true) {
                var count = RandomAccess.Read(buffer: buffer.AsSpan(start: length), fileOffset: length, handle: handle);

                if (count == 0) { break; }
                length += count;
                if (length == buffer.Length) {
                    var larger = ArrayPool<byte>.Shared.Rent(minimumLength: checked((buffer.Length * 2)));

                    buffer.AsSpan().CopyTo(destination: larger);
                    ArrayPool<byte>.Shared.Return(array: buffer);
                    buffer = larger;
                }
            }
            var digest = Sha256Digest.Compute(content: buffer.AsSpan(length: length, start: 0));

            return (((previous is not null) && (previous.Digest == digest)) ? previous : new CodeFile(Content: buffer.AsSpan(length: length, start: 0).ToArray(), Digest: digest, Path: path));
        } finally {
            ArrayPool<byte>.Shared.Return(array: buffer);
        }
    }
}
