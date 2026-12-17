using Puck.Assets;

namespace Puck.Launcher.Release;

/// <summary>The <see cref="IUpdateStager"/> every <c>AddSelfUpdate</c> registration wires: <see cref="IReleaseSource"/>
/// for transport, a <see cref="ContentAddressedStore"/> rooted at <c>&lt;cacheRoot&gt;/objects/</c> for the
/// download/verify/dedup cache, and <c>&lt;cacheRoot&gt;/versions/&lt;version&gt;/</c> as the staged directory a
/// <see cref="IUpdateApplier"/> points the stub at.</summary>
/// <param name="source">The transport to fetch missing files through.</param>
/// <param name="cache">The content-addressed object cache.</param>
/// <param name="cacheRoot">The root directory staged versions live under.</param>
/// <param name="progress">Told how far the download and the install have come.</param>
public sealed class ContentAddressedUpdateStager(IReleaseSource source, ContentAddressedStore cache, string cacheRoot, IProgress<UpdateProgress>? progress = null) : IUpdateStager {
    // What an install leaves free beyond its own files, so the game it installs can still write.
    private const long Reserve = (256L * 1024L * 1024L);

    private readonly ContentAddressedStore m_cache = cache;
    private readonly string m_cacheRoot = Path.GetFullPath(path: cacheRoot);
    private readonly IProgress<UpdateProgress>? m_progress = progress;
    private readonly IReleaseSource m_source = source;

    // A file is downloaded as its packed object when the manifest names one.
    private static long DownloadSize(ReleasePayloadFile file) => (file.Packed?.Size ?? file.Size);
    // Why the install root's volume cannot hold what is about to be written, or null when it can or nobody can say.
    private string? LacksRoom(long needed) {
        try {
            var free = new DriveInfo(driveName: Directory.CreateDirectory(path: m_cacheRoot).FullName).AvailableFreeSpace;

            return ((free < (needed + Reserve)) ? $"{m_cacheRoot} has {(free / 1e9):F1} GB free and this release needs {((needed + Reserve) / 1e9):F1} GB there; nothing was downloaded" : null);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException) {
            return null;
        }
    }
    // Where objects are fetched and unpacked before the store takes them: on its volume, so taking one is a move.
    private string Incoming => Path.Combine(path1: m_cache.Root, path2: "incoming");

    // Fetches one file's object into the store through files alone, unpacking it when it travels packed. No object is held
    // in memory: the engine's image is hundreds of megabytes, and sixteen fetches run at once.
    private async Task<string?> FetchAsync(ReleasePayloadFile file, ContentPin pin, Action<long> received, CancellationToken cancellationToken) {
        var wire = Path.Combine(path1: Incoming, path2: $"{pin.Hex}.wire");

        if (file.Packed is not { } packed) {
            if (await ReleaseObjectFetch.TryFetchToFileAsync(cancellationToken: cancellationToken, length: file.Size, path: wire, pin: pin, received: received, source: m_source).ConfigureAwait(continueOnCapturedContext: false) is { } refused) { return refused; }
            m_cache.Adopt(path: wire, pin: pin);
            return null;
        }
        if (await ReleaseObjectFetch.TryFetchToFileAsync(cancellationToken: cancellationToken, length: packed.Size, path: wire, pin: ContentPin.Parse(text: packed.Hash), received: received, source: m_source).ConfigureAwait(continueOnCapturedContext: false) is { } why) { return why; }

        var unpacked = Path.Combine(path1: Incoming, path2: $"{pin.Hex}.file");

        try {
            bool whole;

            using (var from = new FileStream(options: new FileStreamOptions { Access = FileAccess.Read, BufferSize = (1 << 16), Mode = FileMode.Open, Share = FileShare.Read }, path: wire))
            using (var to = new FileStream(options: new FileStreamOptions { Access = FileAccess.ReadWrite, BufferSize = (1 << 16), Mode = FileMode.Create, Share = FileShare.None }, path: unpacked)) {
                whole = (ReleasePacking.Unpack(destination: to, packed: from, size: file.Size) && (to.Length == file.Size));
                to.Position = 0;
                whole = (whole && (ContentPin.Compute(content: to) == pin));
                if (whole) { to.Flush(flushToDisk: true); }
            }
            if (!whole) { return "was packed from other bytes than the manifest names"; }
            m_cache.Adopt(path: unpacked, pin: pin);
            return null;
        } finally {
            File.Delete(path: wire);
            File.Delete(path: unpacked);
        }
    }

    /// <inheritdoc/>
    [OffPool(reason: OffPoolReason.Io)]
    public async Task<UpdateStageResult> StageAsync(ReleaseManifest manifest, string rid, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(argument: manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: rid);

        var errors = ReleaseCanonicalizer.Validate(document: manifest);

        if (errors.Count != 0) {
            return UpdateStageResult.Refuse(reason: $"manifest fails structural validation: {errors[0]}");
        }

        var payload = manifest.Payloads.FirstOrDefault(predicate: candidate => string.Equals(
            a: candidate.Rid,
            b: rid,
            comparisonType: StringComparison.Ordinal
        ));

        if (payload is null) {
            return UpdateStageResult.Refuse(reason: $"manifest for version '{manifest.Version}' declares no payload for rid '{rid}'");
        }

        var downloaded = 0;
        var reused = 0;
        // Each pin is fetched once, however many files name it, so no two fetches write the same object.
        var missing = new Dictionary<ContentPin, ReleasePayloadFile>();

        foreach (var file in payload.Files) {
            if (!ContentPin.TryParse(
                pin: out var pin,
                text: file.Hash
            )) {
                return UpdateStageResult.Refuse(reason: $"file '{file.Path}' names '{file.Hash}', which is not a well-formed content pin");
            }
            if (m_cache.Contains(pin: pin) || !missing.TryAdd(key: pin, value: file)) {
                reused++;
            }
        }

        var total = missing.Values.Sum(selector: DownloadSize);

        // Every file stands twice: in the object cache the next update reuses, and in the version.
        if (LacksRoom(needed: (missing.Values.Sum(selector: static file => file.Size) + payload.Files.Sum(selector: static file => file.Size))) is { } full) {
            return UpdateStageResult.Refuse(reason: full);
        }

        // What an earlier, interrupted attempt left half fetched is fetched again; nothing else writes here while the caller
        // holds the install's publication lease.
        if (Directory.Exists(path: Incoming)) { Puck.Confinement.ConfinedDirectory.RemoveTree(path: Incoming); }
        _ = Directory.CreateDirectory(path: Incoming);

        var done = 0L;
        string? refusal = null;
        void Received(long bytes) => m_progress?.Report(value: new UpdateProgress(Done: Interlocked.Add(location1: ref done, value: bytes), Stage: "downloading", Total: total));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token: cancellationToken);

        try {
            await Parallel.ForEachAsync(
                body: async (entry, token) => {
                    if (await FetchAsync(cancellationToken: token, file: entry.Value, pin: entry.Key, received: Received).ConfigureAwait(continueOnCapturedContext: false) is { } why) {
                        _ = Interlocked.CompareExchange(comparand: null, location1: ref refusal, value: $"file '{entry.Value.Path}' (hash {entry.Value.Hash}) {why} — refused rather than staged");
                        await stop.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
                        return;
                    }
                    _ = Interlocked.Increment(location: ref downloaded);
                },
                parallelOptions: new ParallelOptions { CancellationToken = stop.Token, MaxDegreeOfParallelism = ReleaseObjectFetch.Parallelism },
                source: missing
            ).ConfigureAwait(continueOnCapturedContext: false);
        } catch (OperationCanceledException) when ((refusal is not null) && !cancellationToken.IsCancellationRequested) {
            // A refused object stopped the other fetches; the refusal below names it.
        }
        if (refusal is not null) {
            return UpdateStageResult.Refuse(reason: refusal);
        }

        var versionDirectory = Path.Combine(
            path1: m_cacheRoot,
            path2: "versions",
            path3: manifest.Version
        );

        // A previous attempt can stop after writing files but before UpdateService persists an install intent.
        // A later signed manifest for this version may omit some of those files. Its payload is the complete
        // file set, so rebuild the inactive directory instead of inheriting undeclared executable content.
        // The caller holds the install lease and has excluded the current version before entering staging. The removal is
        // a prune's: refused while a process runs from the directory, and never through a link.
        try {
            _ = InstallPruner.RemoveVersion(installRoot: m_cacheRoot, version: manifest.Version);
        } catch (IOException error) {
            return UpdateStageResult.Refuse(reason: $"the earlier staging of '{manifest.Version}' cannot be replaced: {error.Message}");
        }

        var written = 0L;
        var size = payload.Files.Sum(selector: static file => file.Size);

        foreach (var file in payload.Files) {
            if (!ContentPin.TryParse(
                pin: out var pin,
                text: file.Hash
            )) {
                return UpdateStageResult.Refuse(reason: $"file '{file.Path}' names '{file.Hash}', which is not a well-formed content pin");
            }

            var objectPath = ContentAddressedStore.ObjectPath(root: m_cache.Root, pin: pin);

            if (!File.Exists(path: objectPath)) {
                return UpdateStageResult.Refuse(reason: $"file '{file.Path}' (hash {file.Hash}) is missing from the cache after staging — refused rather than writing a partial install");
            }

            var destinationPath = Path.Combine(
                path1: versionDirectory,
                path2: file.Path
            );

            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: destinationPath)!);
            // Flushed as it is written, while this writer still holds the only handle: the applier then only reads the file
            // to verify it, and the release record never selects a version whose bytes could be lost to a power failure.
            // The version directory was just removed, so every file is created here, with the mode its record names. The
            // object is verified as it is copied, a piece at a time.
            var options = new FileStreamOptions { Access = FileAccess.Write, BufferSize = 0, Mode = FileMode.CreateNew, Share = FileShare.None };

            if (!OperatingSystem.IsWindows()) { options.UnixCreateMode = ReleaseFileMode.Of(file: file); }
            var (copied, copiedPin) = await CopyAsync(cancellationToken: cancellationToken, destination: options, destinationPath: destinationPath, source: objectPath).ConfigureAwait(continueOnCapturedContext: false);

            if ((copied != file.Size) || (copiedPin != pin)) {
                // An object that is present yet does not hash to its pin is corrupt: it is deleted, so the next attempt finds
                // the pin missing and downloads it again rather than refusing forever.
                File.Delete(path: objectPath);
                File.Delete(path: destinationPath);
                return UpdateStageResult.Refuse(reason: ((copied != file.Size)
                    ? $"file '{file.Path}' holds {copied} bytes at staging time, but the manifest declares {file.Size} — refused, and the next attempt downloads it again"
                    : $"file '{file.Path}' (hash {file.Hash}) was corrupt in the cache and has been deleted — refused, and the next attempt downloads it again"));
            }
            written += file.Size;
            m_progress?.Report(value: new UpdateProgress(Done: written, Stage: "installing", Total: size));
        }

        Puck.Confinement.ConfinedDirectory.RemoveTree(path: Incoming);
        return new UpdateStageResult(
            FilesDownloaded: downloaded,
            FilesReused: reused,
            RefusalReason: null,
            Staged: true,
            StagedPath: versionDirectory
        );
    }

    // Copies an object into a version's file and hashes what it copied, a piece at a time, flushing the file to the disk.
    private static async Task<(long Copied, ContentPin Pin)> CopyAsync(string source, string destinationPath, FileStreamOptions destination, CancellationToken cancellationToken) {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(minimumLength: (1 << 20));

        try {
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(hashAlgorithm: System.Security.Cryptography.HashAlgorithmName.SHA256);
            await using var from = new FileStream(options: new FileStreamOptions { Access = FileAccess.Read, BufferSize = 0, Mode = FileMode.Open, Options = FileOptions.SequentialScan, Share = FileShare.Read }, path: source);
            await using var to = new FileStream(options: destination, path: destinationPath);
            var copied = 0L;

            for (int read; ((read = await from.ReadAsync(buffer: buffer, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false)) > 0);) {
                hash.AppendData(data: buffer, count: read, offset: 0);
                await to.WriteAsync(buffer: buffer.AsMemory(length: read, start: 0), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                copied += read;
            }
            to.Flush(flushToDisk: true);
            return (copied, ContentPin.FromDigest(digest: hash.GetHashAndReset()));
        } finally {
            System.Buffers.ArrayPool<byte>.Shared.Return(array: buffer);
        }
    }
}
