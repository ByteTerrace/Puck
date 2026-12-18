using Puck.Assets;

namespace Puck.Launcher.Release;

/// <summary>
/// A release source backed by a local directory — the exact tree <c>puck channel publish</c> writes: a
/// <c>manifest.json</c> per channel under <c>&lt;root&gt;/&lt;channel&gt;/manifest.json</c>, and payload files under
/// <c>&lt;root&gt;/objects/sha256/&lt;hex[0..2]&gt;/&lt;hex64&gt;</c> — <see cref="ContentAddressedStore"/>'s
/// own layout, so a canary's leg-private install tree and a developer's local dry-run publish read identically. No
/// network, no credential — the loopback twin of <see cref="HttpReleaseSource"/>.
/// </summary>
/// <param name="root">The directory tree's root.</param>
public sealed class DirectoryReleaseSource(string root) : IReleaseSource {
    private readonly string m_root = Path.GetFullPath(path: root);

    // Below these a compressed copy saves less than the request and the second hash cost.
    private const long SmallestPacked = 1024;
    private const double WorthPacking = 0.9;

    /// <summary>Publishes one runtime's built directory (<see cref="Publish(IReadOnlyList{ValueTuple{string, string}}, ReleaseManifest, Func{ReleaseManifest, ReleaseManifest}?, Func{string, bool}?, bool)"/>).</summary>
    /// <param name="input">The built directory.</param>
    /// <param name="rid">The runtime identifier the payload targets.</param>
    /// <param name="manifest">The manifest whose payloads this replaces.</param>
    /// <param name="sign">Signs the complete manifest, or <see langword="null"/> to write it unsigned.</param>
    /// <param name="include">Admits a file by its slashed relative path, or <see langword="null"/> to admit every file.</param>
    /// <returns>The manifest written.</returns>
    /// <exception cref="IOException">No file was admitted, or a file cannot be read or written.</exception>
    public ReleaseManifest Publish(string input, string rid, ReleaseManifest manifest, Func<ReleaseManifest, ReleaseManifest>? sign = null, Func<string, bool>? include = null) =>
        Publish(include: include, inputs: [(rid, input)], manifest: manifest, pack: false, sign: sign);
    /// <summary>Publishes a built directory for each runtime into this source's ordinary content-addressed layout: every file, or every
    /// file <paramref name="include"/> admits, becomes a payload file named by its slashed path relative to
    /// its directory, executable as <see cref="ReleaseFileMode.IsExecutable"/> reads it. Optional signing runs after the complete payload inventory is known.</summary>
    /// <param name="inputs">Each runtime identifier with the directory built for it.</param>
    /// <param name="manifest">The manifest whose payloads this replaces.</param>
    /// <param name="sign">Signs the complete manifest, or <see langword="null"/> to write it unsigned.</param>
    /// <param name="include">Admits a file by its slashed relative path, or <see langword="null"/> to admit every file.</param>
    /// <param name="pack">Whether a file that compresses well is held compressed (<see cref="ReleasePayloadFile.Packed"/>), so
    /// its download is smaller. The launcher's files never are: a first install fetches them by their own hash.</param>
    /// <returns>The manifest written.</returns>
    /// <exception cref="IOException">No file was admitted, or a file cannot be read or written.</exception>
    public ReleaseManifest Publish(IReadOnlyList<(string Rid, string Input)> inputs, ReleaseManifest manifest, Func<ReleaseManifest, ReleaseManifest>? sign = null, Func<string, bool>? include = null, bool pack = false) {
        manifest = manifest with { Payloads = [.. inputs.Select(selector: input => StorePayload(include: include, input: input.Input, pack: pack, rid: input.Rid))] };
        manifest = (sign?.Invoke(manifest) ?? manifest);
        var canonical = ReleaseCanonicalizer.Canonicalize(manifest);
        var channel = Path.Combine(path1: m_root, path2: manifest.Channel);

        Directory.CreateDirectory(path: channel);
        Puck.Confinement.AtomicFile.WriteAllBytes(Path.Combine(path1: channel, path2: ChannelSubscription.ManifestFileName), canonical.Bytes);
        return manifest;
    }
    /// <summary>Stores one runtime's objects without changing the visible channel. A publisher can check the entire
    /// release before replacing the manifest.</summary>
    /// <param name="input">The built directory.</param>
    /// <param name="rid">The runtime identifier.</param>
    /// <param name="include">Selects files by their relative paths.</param>
    /// <param name="pack">Whether to compress files that benefit.</param>
    /// <returns>The inventory for this runtime.</returns>
    [OffPool(reason: OffPoolReason.Tool)]
    public ReleasePayload StorePayload(string input, string rid, Func<string, bool>? include, bool pack) {
        var store = new ContentAddressedStore(m_root);
        var directory = Path.GetFullPath(path: input);
        var paths = Directory.EnumerateFiles(path: directory, searchOption: SearchOption.AllDirectories, searchPattern: "*")
            .Where(predicate: path => (include?.Invoke(arg: Puck.Abstractions.PuckPaths.Relative(path: path, relativeTo: directory)) ?? true))
            .ToArray();
        var files = new ReleasePayloadFile[paths.Length];

        if (files.Length == 0) { throw new IOException(message: $"No release files under {directory}"); }
        // Compressing is the whole cost of a publish; half the machine keeps it responsive.
        Parallel.For(body: index => files[index] = Store(pack: pack, path: paths[index], relative: Puck.Abstractions.PuckPaths.Relative(path: paths[index], relativeTo: directory), store: store),
            fromInclusive: 0, parallelOptions: new ParallelOptions { MaxDegreeOfParallelism = (pack ? Math.Max(val1: 1, val2: (Environment.ProcessorCount / 2)) : 1) }, toExclusive: paths.Length);
        return new ReleasePayload(Files: files, Rid: rid);
    }

    private static ReleasePayloadFile Store(ContentAddressedStore store, string path, string relative, bool pack) {
        var bytes = File.ReadAllBytes(path: path);
        var executable = ReleaseFileMode.IsExecutable(content: bytes, path: path);

        if (pack && (bytes.LongLength >= SmallestPacked) && !relative.StartsWith(comparisonType: StringComparison.Ordinal, value: $"{PlayerBuildLayout.LauncherDirectoryName}/")) {
            var packed = ReleasePacking.Pack(content: bytes);

            if (packed.LongLength <= (bytes.LongLength * WorthPacking)) {
                return new ReleasePayloadFile(Executable: executable, Hash: ContentPin.Compute(content: bytes).ToString(), Packed: new ReleasePackedObject(Hash: store.Put(content: packed).ToString(), Size: packed.LongLength), Path: relative, Size: bytes.LongLength);
            }
        }
        return new ReleasePayloadFile(Executable: executable, Hash: store.Put(content: bytes).ToString(), Path: relative, Size: bytes.LongLength);
    }

    /// <inheritdoc/>
    public async Task<bool> TryGetFileAsync(ContentPin pin, Stream destination, long length, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(argument: destination);
        ArgumentOutOfRangeException.ThrowIfNegative(value: length);

        var objectPath = ContentAddressedStore.ObjectPath(
            pin: pin,
            root: m_root
        );

        if (!File.Exists(path: objectPath)) {
            return false;
        }

        await using var source = File.OpenRead(path: objectPath);

        if (source.Length != length) {
            return false;
        }

        return (await ReleaseSourceReader.CopyBoundedAsync(
            cancellationToken: cancellationToken,
            destination: destination,
            maximumBytes: length,
            source: source
        ).ConfigureAwait(continueOnCapturedContext: false) == length);
    }
    /// <inheritdoc/>
    public async Task<ReleaseSourceResult> TryGetLatestManifestAsync(string channel, CancellationToken cancellationToken) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: channel);

        var manifestPath = Path.Combine(
            path1: m_root,
            path2: channel,
            path3: ChannelSubscription.ManifestFileName
        );

        if (!File.Exists(path: manifestPath)) {
            return new ReleaseSourceResult(
                Found: false,
                ManifestBytes: [],
                RefusalReason: $"no manifest at '{manifestPath}'"
            );
        }

        await using var source = File.OpenRead(path: manifestPath);
        using var buffer = new MemoryStream();

        if ((source.Length > ReleaseSourceReader.MaximumManifestBytes) ||
            (await ReleaseSourceReader.CopyBoundedAsync(cancellationToken: cancellationToken, destination: buffer,
                maximumBytes: ReleaseSourceReader.MaximumManifestBytes, source: source).ConfigureAwait(continueOnCapturedContext: false) is null)) {
            return new ReleaseSourceResult(Found: false, ManifestBytes: [], RefusalReason: "release manifest exceeds the byte limit");
        }

        return new ReleaseSourceResult(
            Found: true,
            ManifestBytes: buffer.ToArray(),
            RefusalReason: null
        );
    }
}
