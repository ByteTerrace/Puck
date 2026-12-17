using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;

namespace Puck.Cli;

/// <summary>One worktree's CLI inputs. Line one of build/cli.inputs is the minimum resolver protocol.
/// The remaining lines name inputs in addition to the CLI's live project graph.</summary>
public sealed record CliSources(string Checkout, string GitDirectory, string CommonDirectory, string Key, int RequiredProtocol) {
    public const string StoreName = "puck-cli";
    public const string Entry = "Puck.Cli.Tools.dll";
    public const string EngineEntry = "Puck.Cli.dll";
    public bool Engine { get; init; }
    public string Artifact => Engine ? EngineEntry : Entry;
    public string ProjectFile => Engine ? EngineProject : Project;
    public BuildArtifactStore Store => new(root: Path.Combine(path1: CommonDirectory, path2: StoreName), capacity: 16);
    public const int Protocol = 3;
    /// <summary>What a miss can rely on the helper to do, apart from the lease protocol it speaks. Raise it with every
    /// fix to how a miss is resolved (<c>CliResolver</c>, <c>CliHost</c>, the engine's key): the lease record keeps
    /// naming a live older build until a holder with a higher capability replaces it, so an unraised fix never reaches a
    /// machine that still holds one. 1 runs the last build of a broken tree. 2 answers a worktree that has none, and
    /// keys the engine without the declarations its own build regenerates. 3 also serves the Operator there.
    /// 4 restores the packages named by the key even after a lock-only change.</summary>
    public const int ResolverCapability = 4;
    public const string Project = "src/Puck.Cli.Tools/Puck.Cli.Tools.csproj";
    public const string EngineProject = "src/Puck.Cli/Puck.Cli.csproj";
    public const string Inputs = "build/cli.inputs";
    /// <summary>The machine's shared lease directory: <c>LeaseFiles.DirectoryUnderCheckout</c> in the main checkout.</summary>
    public string LeaseRoot => Path.Combine(path1: Path.GetDirectoryName(path: CommonDirectory)!, path2: ".claude", path3: "leases");

    /// <summary>Opens the build the lease root's protocol record names (<c>CliLease.AgreeOnProtocol</c>): a published
    /// CLI that took a lease there, which speaks the recorded lease protocol and so can take the build lease a cache miss
    /// needs when an installed helper is older. Only a build this checkout's store publishes is run. Null otherwise.</summary>
    public BuildArtifact? OpenLeaseSpeaker() {
        var named = CliLeaseSpeaker.Read(lines: Puck.Hosting.LiveFiles.ReadLines(path: Path.Combine(path1: LeaseRoot, path2: "protocol")));
        if (named is null || (named.LauncherProtocol < RequiredProtocol) || (named.ResolverCapability < ResolverCapability)) { return null; }
        var key = named.PublishedKey(store: Store.Root);

        return IsKey(text: key) ? Store.OpenPublished(artifactName: named.Entry, key: key!) : null;
    }

    // The worktree's own Git directory names the last build its sources resolved to: the build a worktree whose
    // current sources do not build runs meanwhile.
    private string LastBuildRecord => Path.Combine(path1: GitDirectory, path2: Engine ? "puck-cli.last" : "puck-tools.last");

    /// <summary>Records <paramref name="key"/> as the worktree's last build when it names another. A session that
    /// cannot write the Git directory leaves the record as it was.</summary>
    /// <param name="key">The key of the build this worktree's sources resolved to.</param>
    public void RememberBuild(string key) {
        var record = LastBuildRecord;

        try {
            if (Puck.Hosting.LiveFiles.ReadLines(path: record) is [var recorded] && (recorded == key)) { return; }
            var staged = $"{record}.{Environment.ProcessId}.{Guid.NewGuid():N}";

            try {
                File.WriteAllText(path: staged, contents: key);
                File.Move(sourceFileName: staged, destFileName: record, overwrite: true);
            } finally {
                File.Delete(path: staged);
            }
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            // A read-only session or a racing writer: the record is advice.
        }
    }

    /// <summary>Opens the worktree's last build (<see cref="RememberBuild"/>) while the store still publishes it.</summary>
    /// <returns>The held build, or <see langword="null"/> when none is recorded or it was evicted.</returns>
    public BuildArtifact? OpenLastBuild() =>
        ((Puck.Hosting.LiveFiles.ReadLines(path: LastBuildRecord) is [var key]) && IsKey(text: key) && (key != Key))
            ? Store.OpenPublished(artifactName: Artifact, key: key)
            : null;

    /// <summary>The file in the launcher's directory naming its installed helper's key (<c>CliLauncher</c>).</summary>
    public const string HelperPointer = "puck-helper";

    /// <summary>Opens the helper installed beside a launcher, in its own store under <see cref="StoreName"/>.</summary>
    /// <param name="directory">The launcher's directory.</param>
    /// <returns>The held helper build, or null when the pointer names no published helper.</returns>
    public static BuildArtifact? OpenHelper(string directory) =>
        ((Puck.Hosting.LiveFiles.ReadLines(path: Path.Combine(path1: directory, path2: HelperPointer)) is [var key]) && IsKey(text: key))
            ? new BuildArtifactStore(root: Path.Combine(path1: directory, path2: StoreName)).OpenPublished(artifactName: Entry, key: key)
            : null;

    /// <summary>Whether text spells a key of a CLI store: 32 lowercase hexadecimal digits.</summary>
    public static bool IsKey(string? text) => (text is { Length: 32 }) && text.All(predicate: char.IsAsciiHexDigitLower);

    // A worktree from before the launcher contract builds under every root its CLI could read.
    private const string LegacyInputs = "1\nbuild\nsrc\nlib\nbranding\n.editorconfig\n.gitattributes\n.gitignore\nCodeMetricsConfig.txt\n" +
        "Directory.Build.props\nDirectory.Build.targets\nDirectory.Build.rsp\nPuck.slnx\nglobal.json\nnuget.config\n";

    // Start one pathspec-less `git status --untracked-files=normal` while reading `.git/index` in process on the
    // calling thread (overlapping I/O with git startup and avoiding a second `git ls-files` process). Untracked
    // directories touching any input root are expanded on demand, and changed files are hashed in process.
    public static async Task<CliSources> ReadAsync(string checkout, CancellationToken cancellationToken = default, bool engine = false) {
        // References resolve to full paths. A caller may spell the same worktree with mixed separators.
        checkout = Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: checkout));
        var manifest = Path.Combine(path1: checkout, path2: Inputs);
        var inputs = (File.Exists(path: manifest) ? File.ReadAllText(path: manifest) : LegacyInputs).ReplaceLineEndings(replacementText: "\n").TrimEnd().Split(separator: '\n');

        if ((inputs.Length < 2) || !int.TryParse(s: inputs[0], out var required) || (required < 1)) {
            throw new InvalidDataException(message: $"{checkout}/{Inputs} must name a launcher protocol and its build inputs.");
        }
        if (required > Protocol) {
            throw new InvalidOperationException(message: $"This checkout needs puck launcher protocol {required}, this launcher supports {Protocol}. Update the launcher from this checkout (docs/reference/cli.md#installing-the-checkouts-cli-on-path).");
        }
        // The first two protocols publish only the full CLI. Preserve their keys for existing worktrees.
        engine |= (required < 3);
        var (gitDirectory, commonDirectory) = GitDirectoriesOf(checkout: checkout);
        var statusTask = QueryGitAsync(checkout: checkout, arguments: ["status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=normal"], cancellationToken: cancellationToken);
        // Protocol one listed the complete closure. Keep its key across upgrades, including on a read-only hit.
        var roots = inputs[1..];
        var filter = new RootFilter(roots: (required == 1) ? roots : roots.Concat(second: ProjectClosure.IndexRoots(repositoryRoot: checkout, start: engine ? EngineProject : Project)));
        var files = GitIndexReader.TryRead(gitDirectory: gitDirectory, checkout: checkout, filter: filter, files: out var parsed)
            ? parsed!
            : await QueryIndexFallbackAsync(checkout: checkout, filter: filter, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

        var statusOutput = await statusTask.ConfigureAwait(continueOnCapturedContext: false);
        var (unstaged, untrackedDirs) = PartitionStatus(statusOutput: statusOutput, filter: filter);

        if (untrackedDirs.Count > 0) {
            var expanded = await QueryGitAsync(checkout: checkout, arguments: ["status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=all", "--", .. untrackedDirs], cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

            CollectExpandedEntries(statusOutput: expanded, filter: filter, unstaged: unstaged);
        }
        ApplyUnstaged(checkout: checkout, unstaged: unstaged, files: files);
        if (engine && (required >= 3)) {
            // The engine's own build rewrites these, so a key that held them would discard the build that changed one.
            var regenerated = ProjectClosure.Regenerated(repositoryRoot: checkout);

            foreach (var path in files.Keys.Where(predicate: path => regenerated(obj: path)).ToArray()) { _ = files.Remove(key: path); }
        }

        return new CliSources(Checkout: checkout, GitDirectory: gitDirectory, CommonDirectory: commonDirectory, Key: ComputeKey(files: files, protocol: required, engine: engine), RequiredProtocol: required) { Engine = engine };
    }

    private static Task<string> QueryGitAsync(string checkout, string[] arguments, CancellationToken cancellationToken) => Task.Run(function: () =>
        SourceTreeStamp.TryGit(checkout: checkout, arguments: ["--literal-pathspecs", .. arguments], stdout: out var text, reason: out var reason)
            ? text : throw new IOException(message: reason), cancellationToken: cancellationToken);

    private static async Task<Dictionary<string, string>> QueryIndexFallbackAsync(string checkout, RootFilter filter, CancellationToken cancellationToken) {
        var stage = await QueryGitAsync(checkout: checkout, arguments: ["ls-files", "--stage", "-z"], cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        var files = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var entry in stage.Split(separator: '\0', options: StringSplitOptions.RemoveEmptyEntries)) {
            var tab = entry.IndexOf(value: '\t');

            var path = entry[(tab + 1)..];

            if (!filter.Matches(path: path)) { continue; }
            if ((tab < 10) || (entry[tab - 1] != '0')) { throw new IOException(message: $"Unmerged CLI input in {checkout}: {entry}"); }
            if (SourceTreeStamp.IsBuildInput(path: path)) { files[path] = entry[7..(tab - 2)]; }
        }
        return files;
    }

    private static (List<string> Unstaged, List<string> UntrackedDirs) PartitionStatus(string statusOutput, RootFilter filter) {
        List<string> unstaged = [];
        List<string> untrackedDirs = [];

        foreach (var line in statusOutput.Split(separator: '\0', options: StringSplitOptions.RemoveEmptyEntries)) {
            if ((line.Length <= 3) || (line[1] == ' ')) { continue; }
            var path = line[3..];

            if ((line[0] == '?') && (line[1] == '?') && path.EndsWith(value: '/')) {
                var dir = path[..^1];

                if (filter.Matches(path: dir) || filter.IsAncestorOfAnyRoot(directoryWithSlash: path)) {
                    untrackedDirs.Add(item: dir);
                }
            } else if (filter.Matches(path: path) && SourceTreeStamp.IsBuildInput(path: path)) {
                unstaged.Add(item: line);
            }
        }
        return (unstaged, untrackedDirs);
    }

    private static void CollectExpandedEntries(string statusOutput, RootFilter filter, List<string> unstaged) {
        foreach (var line in statusOutput.Split(separator: '\0', options: StringSplitOptions.RemoveEmptyEntries)) {
            if ((line.Length <= 3) || (line[1] == ' ')) { continue; }
            var path = line[3..];

            if (filter.Matches(path: path) && SourceTreeStamp.IsBuildInput(path: path)) {
                unstaged.Add(item: line);
            }
        }
    }

    private static void ApplyUnstaged(string checkout, List<string> unstaged, Dictionary<string, string> files) {
        StringBuilder? symlinks = null;

        foreach (var line in unstaged) {
            var path = line[3..];
            var fullPath = Path.Combine(path1: checkout, path2: path);

            if (!File.Exists(path: fullPath)) {
                _ = files.Remove(key: path);
                continue;
            }
            if ((File.GetAttributes(path: fullPath) & FileAttributes.ReparsePoint) != 0) {
                symlinks ??= new StringBuilder();
                _ = symlinks.Append(value: line).Append(value: '\0');
                continue;
            }
            files[path] = HashBlob(fullPath: fullPath);
        }
        if (symlinks is not null) {
            foreach (var change in SourceTreeStamp.ReadChanges(checkout: checkout, status: symlinks.ToString())) {
                if (change.Content == "absent") { _ = files.Remove(key: change.Path); }
                else { files[change.Path] = change.Content; }
            }
        }
    }

    private static string HashBlob(string fullPath) {
        using var stream = new FileStream(path: fullPath, mode: FileMode.Open, access: FileAccess.Read, share: FileShare.ReadWrite | FileShare.Delete, bufferSize: 16384);
        using var hasher = IncrementalHash.CreateHash(hashAlgorithm: HashAlgorithmName.SHA1);
        Span<byte> header = stackalloc byte[32];

        _ = Utf8.TryWrite(destination: header, handler: $"blob {stream.Length}\0", bytesWritten: out var headerLength);
        hasher.AppendData(data: header[..headerLength]);
        var buffer = ArrayPool<byte>.Shared.Rent(minimumLength: 16384);

        try {
            int read;

            while ((read = stream.Read(buffer: buffer, offset: 0, count: buffer.Length)) > 0) {
                hasher.AppendData(data: buffer.AsSpan(start: 0, length: read));
            }
        } finally {
            ArrayPool<byte>.Shared.Return(array: buffer);
        }
        Span<byte> hash = stackalloc byte[20];

        _ = hasher.GetHashAndReset(destination: hash);
        return Convert.ToHexStringLower(bytes: hash);
    }

    private static string ComputeKey(Dictionary<string, string> files, int protocol, bool engine) {
        var listing = new StringBuilder(capacity: files.Count * 80);

        _ = listing.Append(value: $"puck.cli.{protocol} {RuntimeInformation.RuntimeIdentifier} CI={Environment.GetEnvironmentVariable(variable: "CI")}").Append(value: '\0');
        if (engine && (protocol >= 3)) { _ = listing.Append(value: "engine\0"); }
        foreach (var path in files.Keys.Order(comparer: StringComparer.Ordinal)) {
            if (!SourceTreeStamp.IsBuildInput(path: path)) { continue; }
            _ = listing.Append(value: path).Append(value: '\0').Append(value: files[path]).Append(value: '\0');
        }
        var digest = SHA256.HashData(source: Encoding.UTF8.GetBytes(s: listing.ToString()));

        return Convert.ToHexStringLower(bytes: digest.AsSpan(start: 0, length: 16));
    }

    // What `git rev-parse --git-common-dir` answers, read from the files it reads: a main checkout's .git directory, or
    // the commondir a linked worktree's gitdir names. A third git process would cost every launch more than the reads.
    private static (string GitDirectory, string CommonDirectory) GitDirectoriesOf(string checkout) {
        var git = Path.Combine(path1: checkout, path2: ".git");

        if (Directory.Exists(path: git)) {
            var full = Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: git));

            return (full, full);
        }
        var link = File.ReadAllText(path: git).Trim();

        if (!link.StartsWith(value: "gitdir:", comparisonType: StringComparison.Ordinal)) { throw new InvalidDataException(message: $"{git} names no gitdir."); }
        var directory = Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: link["gitdir:".Length..].Trim(), basePath: checkout));
        var common = Path.Combine(path1: directory, path2: "commondir");
        var commonDirectory = File.Exists(path: common)
            ? Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: File.ReadAllText(path: common).Trim(), basePath: directory))
            : directory;

        return (directory, commonDirectory);
    }
}

internal sealed class RootFilter {
    private readonly HashSet<string> m_roots;
    private readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> m_lookup;

    public RootFilter(IEnumerable<string> roots) {
        m_roots = new HashSet<string>(comparer: Puck.Confinement.FileSystemCase.Comparer);
        foreach (var root in roots) { _ = m_roots.Add(item: root.TrimEnd(trimChar: '/')); }
        m_lookup = m_roots.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public bool Matches(ReadOnlySpan<char> path) {
        if (m_lookup.Contains(path)) { return true; }
        for (var index = 0; index < path.Length; index++) {
            if ((path[index] == '/') && m_lookup.Contains(path[..index])) { return true; }
        }
        return false;
    }

    public bool IsAncestorOfAnyRoot(string directoryWithSlash) {
        foreach (var root in m_roots) {
            if (root.StartsWith(value: directoryWithSlash, comparisonType: Puck.Confinement.FileSystemCase.Comparison)) { return true; }
        }
        return false;
    }
}

internal static class GitIndexReader {
    private const uint HeaderMagic = 0x44495243; // "DIRC"
    private const int HashSize = 20;
    private const ushort ExtendedFlag = 0x4000;
    private const ushort StageMask = 0x3000;
    private const ushort SkipWorktreeFlag = 0x4000;

    // Reads `.git/index` directly (versions 2, 3, 4; SHA-1) without spawning `git ls-files`. Returns false to fall
    // back to `git ls-files` whenever GIT_INDEX_FILE is set, the file is missing/unreadable, or an unsupported format
    // or extension (v5, SHA-256, split-index, sparse-index, skip-worktree) appears. Unmerged stages still throw.
    public static bool TryRead(string gitDirectory, string checkout, RootFilter filter, out Dictionary<string, string>? files) {
        files = null;
        if (!string.IsNullOrEmpty(value: Environment.GetEnvironmentVariable(variable: "GIT_INDEX_FILE"))) { return false; }

        byte[] bytes;

        try {
            var path = Path.Combine(path1: gitDirectory, path2: "index");

            if (!File.Exists(path: path)) { return false; }
            using var stream = new FileStream(path: path, mode: FileMode.Open, access: FileAccess.Read, share: FileShare.ReadWrite | FileShare.Delete);

            if (stream.Length is < (12 + HashSize) or > int.MaxValue) { return false; }
            bytes = new byte[(int)stream.Length];
            stream.ReadExactly(buffer: bytes);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            return false;
        }
        return TryParse(bytes: bytes, checkout: checkout, filter: filter, files: out files);
    }

    private static bool TryParse(byte[] bytes, string checkout, RootFilter filter, out Dictionary<string, string>? files) {
        files = null;
        var limit = (bytes.Length - HashSize);

        if ((limit < 12) || (BinaryPrimitives.ReadUInt32BigEndian(source: bytes.AsSpan(start: 0, length: 4)) != HeaderMagic)) { return false; }
        var version = BinaryPrimitives.ReadUInt32BigEndian(source: bytes.AsSpan(start: 4, length: 4));
        var count = BinaryPrimitives.ReadUInt32BigEndian(source: bytes.AsSpan(start: 8, length: 4));

        if (version is not (2 or 3 or 4)) { return false; }
        var offset = 12;
        var parsed = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
        var previousPath = ArrayPool<byte>.Shared.Rent(minimumLength: 4096);
        var previousLength = 0;
        var charBuffer = ArrayPool<char>.Shared.Rent(minimumLength: 4096);

        try {
            for (uint entry = 0; entry < count; entry++) {
                if (!TryReadEntry(bytes: bytes, checkout: checkout, charBuffer: ref charBuffer, filter: filter, limit: limit, offset: ref offset, parsed: parsed, previousLength: ref previousLength, previousPath: ref previousPath, version: version)) {
                    return false;
                }
            }
            if (!VerifyExtensions(bytes: bytes, limit: limit, offset: offset)) { return false; }
        } finally {
            ArrayPool<byte>.Shared.Return(array: previousPath);
            ArrayPool<char>.Shared.Return(array: charBuffer);
        }
        files = parsed;
        return true;
    }

    private static bool TryReadEntry(byte[] bytes, int limit, uint version, ref int offset, ref byte[] previousPath, ref int previousLength, ref char[] charBuffer, string checkout, RootFilter filter, Dictionary<string, string> parsed) {
        var entryStart = offset;

        if ((entryStart + 62) > limit) { return false; }
        var oid = bytes.AsSpan(start: (entryStart + 40), length: HashSize);
        var flags = BinaryPrimitives.ReadUInt16BigEndian(source: bytes.AsSpan(start: (entryStart + 60), length: 2));
        var stage = ((flags & StageMask) >> 12);

        offset = (entryStart + 62);
        if ((flags & ExtendedFlag) != 0) {
            if ((version < 3) || ((offset + 2) > limit)) { return false; }
            var extra = BinaryPrimitives.ReadUInt16BigEndian(source: bytes.AsSpan(start: offset, length: 2));

            if ((extra & SkipWorktreeFlag) != 0) { return false; }
            offset += 2;
        }
        if (!TryReadPathBytes(bytes: bytes, entryStart: entryStart, limit: limit, offset: ref offset, previousLength: ref previousLength, previousPath: ref previousPath, version: version, pathBytes: out var pathBytes)) {
            return false;
        }
        if (Encoding.UTF8.GetMaxCharCount(byteCount: pathBytes.Length) > charBuffer.Length) {
            ArrayPool<char>.Shared.Return(array: charBuffer);
            charBuffer = ArrayPool<char>.Shared.Rent(minimumLength: Encoding.UTF8.GetMaxCharCount(byteCount: pathBytes.Length));
        }
        var charCount = Encoding.UTF8.GetChars(bytes: pathBytes, chars: charBuffer);
        var pathSpan = charBuffer.AsSpan(start: 0, length: charCount);

        if (!filter.Matches(path: pathSpan)) { return true; }
        var path = new string(value: pathSpan);

        if (stage != 0) { throw new IOException(message: $"Unmerged CLI input in {checkout}: {path}"); }
        if (SourceTreeStamp.IsBuildInput(path: path)) { parsed[path] = Convert.ToHexStringLower(bytes: oid); }
        return true;
    }

    private static bool TryReadPathBytes(byte[] bytes, int entryStart, int limit, uint version, ref int offset, ref byte[] previousPath, ref int previousLength, out ReadOnlySpan<byte> pathBytes) {
        pathBytes = default;
        if (version < 4) {
            var nul = bytes.AsSpan(start: offset, length: (limit - offset)).IndexOf(value: (byte)0);

            if (nul < 0) { return false; }
            pathBytes = bytes.AsSpan(start: offset, length: nul);
            offset += (nul + 1);
            var pad = ((8 - ((offset - entryStart) & 7)) & 7);

            offset += pad;
            return (offset <= limit);
        }
        if (!TryReadVarint(bytes: bytes, limit: limit, offset: ref offset, value: out var strip) || (strip > previousLength)) { return false; }
        var keep = (previousLength - strip);
        var suffixLength = bytes.AsSpan(start: offset, length: (limit - offset)).IndexOf(value: (byte)0);

        if (suffixLength < 0) { return false; }
        var total = (keep + suffixLength);

        if (total > previousPath.Length) {
            var grown = ArrayPool<byte>.Shared.Rent(minimumLength: Math.Max(val1: total, val2: (previousPath.Length * 2)));

            Buffer.BlockCopy(src: previousPath, srcOffset: 0, dst: grown, dstOffset: 0, count: keep);
            ArrayPool<byte>.Shared.Return(array: previousPath);
            previousPath = grown;
        }
        bytes.AsSpan(start: offset, length: suffixLength).CopyTo(destination: previousPath.AsSpan(start: keep));
        previousLength = total;
        offset += (suffixLength + 1);
        pathBytes = previousPath.AsSpan(start: 0, length: total);
        return true;
    }

    private static bool TryReadVarint(byte[] bytes, int limit, ref int offset, out int value) {
        value = 0;
        if (offset >= limit) { return false; }
        var current = bytes[offset++];
        var decoded = (long)(current & 0x7F);

        while ((current & 0x80) != 0) {
            if (offset >= limit) { return false; }
            current = bytes[offset++];
            decoded = (((decoded + 1) << 7) | (uint)(current & 0x7F));
            if (decoded > int.MaxValue) { return false; }
        }
        value = (int)decoded;
        return true;
    }

    private static bool VerifyExtensions(byte[] bytes, int limit, int offset) {
        while (offset < limit) {
            if ((offset + 8) > limit) { return false; }
            var signature = bytes.AsSpan(start: offset, length: 4);

            // Split index ("link") and sparse directory index ("sdir") alter entry semantics.
            if (signature.SequenceEqual(other: "link"u8) || signature.SequenceEqual(other: "sdir"u8)) { return false; }
            var length = BinaryPrimitives.ReadUInt32BigEndian(source: bytes.AsSpan(start: (offset + 4), length: 4));

            if (length > (uint)(limit - (offset + 8))) { return false; }
            offset += (8 + (int)length);
        }
        return (offset == limit);
    }
}
