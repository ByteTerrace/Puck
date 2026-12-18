using Puck.Assets;
using Puck.Launcher.Release;
using Xunit;

namespace Puck.Launcher.Tests.Release;

/// <summary>Laws over <see cref="ContentAddressedUpdateStager"/>: hash re-verification refuses a bad file, and a
/// file already in the content-addressed cache is never re-fetched.</summary>
public sealed class ContentAddressedUpdateStagerTests : IDisposable {
    private readonly TempStagingRoot m_root = new();

    private static ReleaseManifest ManifestFor(string version, ReleasePayloadFile file) => new(
        App: "puck.world",
        Channel: "stable",
        MinimumSupported: null,
        Notes: null,
        Payloads: [new ReleasePayload(
                Rid: "win-x64",
                Files: [file]
            )],
        Revoked: null,
        Rollout: new ReleaseRollout(Percent: 100),
        Schema: ReleaseManifest.CurrentSchema,
        Signature: null,
        StateGeneration: 1,
        Version: version
    );

    public void Dispose() => m_root.Dispose();
    [Fact]
    public async Task StageAsync_NeverRefetches_AnAlreadyCachedFile() {
        var content = "shared bytes"u8.ToArray();
        var hash = ContentPin.Compute(content: content).ToString();
        var source = new RecordingReleaseSource(files: new Dictionary<string, byte[]> { [hash] = content });
        var cache = new ContentAddressedStore(root: Path.Combine(
            path1: m_root.RootPath,
            path2: "objects"
        ));
        var stager = new ContentAddressedUpdateStager(
            cache: cache,
            cacheRoot: m_root.RootPath,
            source: source
        );
        var file = new ReleasePayloadFile(
            Path: "shared.dll",
            Hash: hash,
            Size: content.Length, Executable: false
        );

        var first = await stager.StageAsync(
            cancellationToken: TestContext.Current.CancellationToken,
            manifest: ManifestFor(
                file: file,
                version: "1.0.0"
            ),
            rid: "win-x64"
        );

        Assert.True(
            condition: first.Staged,
            userMessage: first.RefusalReason
        );
        Assert.Equal(
            expected: 1,
            actual: first.FilesDownloaded
        );
        Assert.Single(collection: source.Requested);

        var second = await stager.StageAsync(
            cancellationToken: TestContext.Current.CancellationToken,
            manifest: ManifestFor(
                file: file,
                version: "1.0.1"
            ),
            rid: "win-x64"
        );

        Assert.True(
            condition: second.Staged,
            userMessage: second.RefusalReason
        );
        Assert.Equal(
            expected: 0,
            actual: second.FilesDownloaded
        );
        Assert.Equal(
            expected: 1,
            actual: second.FilesReused
        );
        // Still exactly one request total — the second version's shared-hash file was never re-fetched.
        Assert.Single(collection: source.Requested);
        Assert.Equal(
            expected: content,
            actual: await File.ReadAllBytesAsync(
                cancellationToken: TestContext.Current.CancellationToken,
                path: Path.Combine(
                    path1: second.StagedPath!,
                    path2: "shared.dll"
                )
            )
        );
    }
    [Fact]
    public async Task StageAsync_Refuses_BadFileHash() {
        var content = "a"u8.ToArray();
        var wrongHash = $"sha256/{new string(
            c: '0',
            count: 64
        )}";
        var source = new RecordingReleaseSource(files: new Dictionary<string, byte[]> { [wrongHash] = content });
        var cache = new ContentAddressedStore(root: Path.Combine(
            path1: m_root.RootPath,
            path2: "objects"
        ));
        var stager = new ContentAddressedUpdateStager(
            cache: cache,
            cacheRoot: m_root.RootPath,
            source: source
        );
        var manifest = ManifestFor(
            version: "1.0.0",
            file: new ReleasePayloadFile(
                Path: "a.dll",
                Hash: wrongHash,
                Size: content.Length, Executable: false
            )
        );

        var result = await stager.StageAsync(
            cancellationToken: TestContext.Current.CancellationToken,
            manifest: manifest,
            rid: "win-x64"
        );

        Assert.False(condition: result.Staged);
        Assert.Contains(
            expectedSubstring: "hash",
            actualString: result.RefusalReason!,
            comparisonType: StringComparison.OrdinalIgnoreCase
        );
    }
    [Fact]
    public async Task StageAsync_RefusesEscapingPathsBeforeFetchingOrWriting() {
        var content = "untrusted bytes"u8.ToArray();
        var hash = ContentPin.Compute(content: content).ToString();
        var source = new RecordingReleaseSource(files: new Dictionary<string, byte[]> { [hash] = content });
        var stager = new ContentAddressedUpdateStager(
            source: source,
            cache: new ContentAddressedStore(root: Path.Combine(path1: m_root.RootPath, path2: "objects")),
            cacheRoot: m_root.RootPath
        );
        var escapedFile = Path.Combine(path1: m_root.RootPath, path2: "escaped.dll");
        var file = new ReleasePayloadFile(Path: "a.dll", Hash: hash, Size: content.Length, Executable: false);
        var candidates = new[] {
            ManifestFor(file: file, version: "2.0.0+/../../escaped"),
            ManifestFor(version: "2.0.0", file: file with { Path = escapedFile }),
        };

        foreach (var manifest in candidates) {
            var result = await stager.StageAsync(manifest: manifest, rid: "win-x64", cancellationToken: TestContext.Current.CancellationToken);

            Assert.False(condition: result.Staged);
        }

        Assert.Empty(collection: source.Requested);
        Assert.False(condition: File.Exists(path: escapedFile));
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: m_root.RootPath, path2: "escaped")));
    }
    [Fact]
    public async Task CorruptCachedObjectIsDeletedSoTheNextAttemptCanDownloadIt() {
        var content = "verified bytes"u8.ToArray();
        var cache = new ContentAddressedStore(root: Path.Combine(path1: m_root.RootPath, path2: "cache"));
        var pin = cache.Put(content: content);

        File.WriteAllText(path: ContentAddressedStore.ObjectPath(root: cache.Root, pin: pin), contents: "corrupt");
        var source = new RecordingReleaseSource(files: new Dictionary<string, byte[]> { [pin.ToString()] = content });
        var stager = new ContentAddressedUpdateStager(source: source, cache: cache, cacheRoot: m_root.RootPath);
        var manifest = ManifestFor(version: "1.0.1", file: new ReleasePayloadFile(Path: "app.dll", Hash: pin.ToString(), Size: content.Length, Executable: false));
        var refused = await stager.StageAsync(manifest: manifest, rid: "win-x64", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: refused.Staged);
        Assert.False(condition: cache.Contains(pin: pin));
        Assert.Empty(collection: source.Requested);
        var repaired = await stager.StageAsync(manifest: manifest, rid: "win-x64", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(condition: repaired.Staged, userMessage: repaired.RefusalReason);
        Assert.Single(collection: source.Requested);
        Assert.Equal(expected: content, actual: File.ReadAllBytes(path: Path.Combine(path1: repaired.StagedPath!, path2: "app.dll")));
    }

    // A packed file travels compressed and installs as itself, and one packed from other bytes than the signed ones does not.
    [InlineData(true)]
    [InlineData(false)]
    [Theory]
    public async Task APackedFileInstallsOnlyAsTheBytesTheManifestNames(bool honest) {
        byte[] content = [.. Enumerable.Repeat(count: 200_000, element: (byte)7)];
        var packed = ReleasePacking.Pack(content: (honest ? content : [.. Enumerable.Repeat(count: 200_000, element: (byte)8)]));
        var source = new RecordingReleaseSource(files: new Dictionary<string, byte[]> { [ContentPin.Compute(content: packed).ToString()] = packed });
        var last = default(UpdateProgress);
        var stager = new ContentAddressedUpdateStager(cache: new ContentAddressedStore(root: Path.Combine(path1: m_root.RootPath, path2: "objects")), cacheRoot: m_root.RootPath, progress: new Watcher(seen: value => { if (value.Stage == "downloading") { last = value; } }), source: source);
        var result = await stager.StageAsync(cancellationToken: TestContext.Current.CancellationToken, manifest: ManifestFor(version: "1.0.0", file: new ReleasePayloadFile(Executable: false, Hash: ContentPin.Compute(content: content).ToString(),
            Packed: new ReleasePackedObject(Hash: ContentPin.Compute(content: packed).ToString(), Size: packed.Length), Path: "app.dll", Size: content.Length)), rid: "win-x64");

        Assert.Equal(actual: result.Staged, expected: honest);
        // The download a person waits for is the packed one.
        Assert.Equal(actual: last, expected: new UpdateProgress(Done: packed.Length, Stage: "downloading", Total: packed.Length));
        if (honest) { Assert.Equal(actual: File.ReadAllBytes(path: Path.Combine(path1: result.StagedPath!, path2: "app.dll")), expected: content); }
    }
    // The engine's image is hundreds of megabytes, and sixteen objects are fetched at once: held in memory, a Steam Deck's
    // installer peaked at 2.1 GB. Every object goes from the network to a file, packed or not.
    [Fact]
    public async Task EveryObjectGoesFromTheNetworkToTheDiskAndNeverIntoMemory() {
        byte[] plain = [.. Enumerable.Repeat(count: 300_000, element: (byte)3)];
        byte[] content = [.. Enumerable.Repeat(count: 400_000, element: (byte)9)];
        var packed = ReleasePacking.Pack(content: content);
        var source = new RecordingReleaseSource(files: new Dictionary<string, byte[]> { [ContentPin.Compute(content: plain).ToString()] = plain, [ContentPin.Compute(content: packed).ToString()] = packed });
        var stager = new ContentAddressedUpdateStager(cache: new ContentAddressedStore(root: Path.Combine(path1: m_root.RootPath, path2: "objects")), cacheRoot: m_root.RootPath, source: source);
        var manifest = (ManifestFor(file: new ReleasePayloadFile(Executable: false, Hash: ContentPin.Compute(content: plain).ToString(), Path: "plain.dll", Size: plain.Length), version: "1.0.0") is var single
            ? (single with { Payloads = [new ReleasePayload(Files: [.. single.Payloads[0].Files, new ReleasePayloadFile(Executable: false, Hash: ContentPin.Compute(content: content).ToString(), Packed: new ReleasePackedObject(Hash: ContentPin.Compute(content: packed).ToString(), Size: packed.Length), Path: "engine.dll", Size: content.Length)], Rid: "win-x64")] })
            : null)!;
        var result = await stager.StageAsync(cancellationToken: TestContext.Current.CancellationToken, manifest: manifest, rid: "win-x64");

        Assert.True(condition: result.Staged, userMessage: result.RefusalReason);
        Assert.Equal(expected: 2, actual: source.Destinations.Count);
        Assert.All(collection: source.Destinations, action: static destination => Assert.False(condition: (destination is MemoryStream), userMessage: "an object was fetched into memory"));
        Assert.Equal(actual: File.ReadAllBytes(path: Path.Combine(path1: result.StagedPath!, path2: "engine.dll")), expected: content);
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: m_root.RootPath, path2: "objects", path3: "incoming")), userMessage: "the half-fetched objects' folder is left");
    }
    [Fact]
    public void PublishingPacksWhatShrinksAndNeverTheLauncher() {
        var input = Directory.CreateDirectory(path: Path.Combine(path1: m_root.RootPath, path2: "build")).FullName;
        var repetitive = new byte[100_000];
        var noise = new byte[100_000];

        new Random(Seed: 1).NextBytes(buffer: noise);
        Directory.CreateDirectory(path: Path.Combine(path1: input, path2: PlayerBuildLayout.LauncherDirectoryName));
        File.WriteAllBytes(bytes: repetitive, path: Path.Combine(path1: input, path2: "engine.dll"));
        File.WriteAllBytes(bytes: noise, path: Path.Combine(path1: input, path2: "rock.mesh"));
        File.WriteAllBytes(bytes: repetitive, path: Path.Combine(path1: input, path2: PlayerBuildLayout.LauncherDirectoryName, path3: "setup"));
        var files = new DirectoryReleaseSource(root: Path.Combine(path1: m_root.RootPath, path2: "tree")).Publish(inputs: [("win-x64", input)], manifest: ManifestFor(file: null!, version: "1.0.0"), pack: true).Payloads.Single().Files.ToDictionary(keySelector: static file => file.Path);

        Assert.True(condition: (files["engine.dll"].Packed!.Size < 1000));
        Assert.Null(@object: files["rock.mesh"].Packed);
        Assert.Null(@object: files["launcher/setup"].Packed);
    }

    private sealed class Watcher(Action<UpdateProgress> seen) : IProgress<UpdateProgress> {
        public void Report(UpdateProgress value) => seen(obj: value);
    }
    private sealed class RecordingReleaseSource(IReadOnlyDictionary<string, byte[]> files) : IReleaseSource {
        public readonly List<string> Requested = [];
        public readonly List<Stream> Destinations = [];

        public Task<bool> TryGetFileAsync(ContentPin pin, Stream destination, long length, CancellationToken cancellationToken) {
            lock (Destinations) {
                Requested.Add(item: pin.ToString());
                Destinations.Add(item: destination);
            }
            if (!files.TryGetValue(
                key: pin.ToString(),
                value: out var bytes
            )) {
                return Task.FromResult(result: false);
            }

            destination.Write(buffer: bytes);

            return Task.FromResult(result: true);
        }
        public Task<ReleaseSourceResult> TryGetLatestManifestAsync(string channel, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
