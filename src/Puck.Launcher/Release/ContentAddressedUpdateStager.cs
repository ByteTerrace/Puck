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
    private async Task<(byte[]? Content, string? Refusal)> FetchAsync(ReleasePayloadFile file, ContentPin pin, Action<long> received, CancellationToken cancellationToken) {
        if (file.Packed is not { } packed) {
            return await ReleaseObjectFetch.TryFetchAsync(cancellationToken: cancellationToken, length: file.Size, pin: pin, received: received, source: m_source).ConfigureAwait(continueOnCapturedContext: false);
        }
        var (content, why) = await ReleaseObjectFetch.TryFetchAsync(cancellationToken: cancellationToken, length: packed.Size, pin: ContentPin.Parse(text: packed.Hash), received: received, source: m_source).ConfigureAwait(continueOnCapturedContext: false);

        if (content is null) { return (null, why); }
        return (((ReleasePacking.Unpack(packed: content, size: file.Size) is { } unpacked) && (ContentPin.Compute(content: unpacked) == pin))
            ? (unpacked, null)
            : (null, "was packed from other bytes than the manifest names"));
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

        var done = 0L;
        string? refusal = null;
        void Received(long bytes) => m_progress?.Report(value: new UpdateProgress(Done: Interlocked.Add(location1: ref done, value: bytes), Stage: "downloading", Total: total));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token: cancellationToken);

        try {
            await Parallel.ForEachAsync(
                body: async (entry, token) => {
                    var (content, why) = await FetchAsync(cancellationToken: token, file: entry.Value, pin: entry.Key, received: Received).ConfigureAwait(continueOnCapturedContext: false);

                    if (content is null) {
                        _ = Interlocked.CompareExchange(comparand: null, location1: ref refusal, value: $"file '{entry.Value.Path}' (hash {entry.Value.Hash}) {why} — refused rather than staged");
                        await stop.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
                        return;
                    }
                    _ = m_cache.Put(content: content);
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

            // The store verifies an object as it reads it, so an object that is present yet unreadable is corrupt: it is
            // deleted, so the next attempt finds the pin missing and downloads it again rather than refusing forever.
            if (!m_cache.TryGet(
                content: out var bytes,
                pin: pin
            )) {
                if (m_cache.Contains(pin: pin)) {
                    File.Delete(path: ContentAddressedStore.ObjectPath(root: m_cache.Root, pin: pin));

                    return UpdateStageResult.Refuse(reason: $"file '{file.Path}' (hash {file.Hash}) was corrupt in the cache and has been deleted — refused, and the next attempt downloads it again");
                }

                return UpdateStageResult.Refuse(reason: $"file '{file.Path}' (hash {file.Hash}) is missing from the cache after staging — refused rather than writing a partial install");
            }

            if (bytes.LongLength != file.Size) {
                return UpdateStageResult.Refuse(reason: $"file '{file.Path}' holds {bytes.LongLength} bytes at staging time, but the manifest declares {file.Size} — refused");
            }

            var destinationPath = Path.Combine(
                path1: versionDirectory,
                path2: file.Path
            );

            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: destinationPath)!);
            // Flushed as it is written, while this writer still holds the only handle: the applier then only reads the file
            // to verify it, and the release record never selects a version whose bytes could be lost to a power failure.
            // The version directory was just removed, so every file is created here, with the mode its record names.
            var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew, Share = FileShare.None };

            if (!OperatingSystem.IsWindows()) { options.UnixCreateMode = ReleaseFileMode.Of(file: file); }
            await using (var stream = new FileStream(options: options, path: destinationPath)) {
                await stream.WriteAsync(buffer: bytes, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                stream.Flush(flushToDisk: true);
            }
            written += file.Size;
            m_progress?.Report(value: new UpdateProgress(Done: written, Stage: "installing", Total: size));
        }

        return new UpdateStageResult(
            FilesDownloaded: downloaded,
            FilesReused: reused,
            RefusalReason: null,
            Staged: true,
            StagedPath: versionDirectory
        );
    }
}
