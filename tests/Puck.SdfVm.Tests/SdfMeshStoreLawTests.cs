using System.Buffers.Binary;
using System.IO.Hashing;
using System.Numerics;
using Puck.Confinement;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws over <see cref="SdfMeshStore"/>, the baked meshes kept between runs: an entry reads back exactly under its key
/// alone, a damaged entry is refused by name and deleted, the store keeps within its capacity, and a bake's identity moves
/// with its kernels.
/// </summary>
public sealed class SdfMeshStoreLawTests {
    private static readonly SdfMeshGeometry Geometry = new(Dynamic: false, Hash: 0x0123_4567_89AB_CDEFul);
    private static readonly UInt128 Identity = 7;

    [Fact]
    public void APlayerReadsAndRestoresThePackageWithoutStampingItAndKeepsReplacementsLocally() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-package-");
        var producer = new SdfMeshStore(scratch.PathOf("package"));
        Assert.True(producer.Write(Identity, Geometry, Mesh(), []));
        Assert.True(SdfMeshStore.WaitForWrites(TimeSpan.FromSeconds(30)));
        var entry = Assert.Single(producer.EntryPaths());
        var original = File.ReadAllBytes(entry);
        File.SetLastWriteTimeUtc(entry, DateTime.UnixEpoch);
        var stamp = File.GetLastWriteTimeUtc(entry);
        var player = new SdfMeshStore(scratch.PathOf("install"), packageDirectory: producer.Directory);
        Assert.True(player.Contains(Identity, Geometry));
        Assert.True(player.Holds(Identity, Geometry));
        Assert.True(player.MayHold(Identity, Geometry));
        Assert.True(player.TryRead(Identity, Geometry, out var mesh, out _, out var why), why);
        Assert.NotNull(mesh);
        mesh.Release();
        Assert.False(Directory.Exists(player.Directory));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(entry));

        Assert.True(player.Write(Identity, Geometry, null, []));
        Assert.True(player.TryPeek(Identity, Geometry, out var local, out _, out why), why);
        Assert.Null(local);
        Assert.True(producer.TryPeek(Identity, Geometry, out var shipped, out _, out why), why);
        Assert.NotNull(shipped);
        shipped.Release();
        Assert.Equal(original, File.ReadAllBytes(entry));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(entry));
        Assert.Throws<ArgumentException>(() => new SdfMeshStore(producer.Directory, packageDirectory: producer.Directory));
        Assert.Throws<ArgumentException>(() => new SdfMeshStore(player.Directory, packageDirectory: player.IntermediateDirectory));
    }

    [Fact]
    public void ARejectedPackageEntryStaysOnDiskWhileTheInstallRepairsIt() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-repair-");
        var producer = new SdfMeshStore(scratch.PathOf("package"));
        Assert.True(producer.Write(Identity, Geometry, null, []));
        Assert.True(SdfMeshStore.WaitForWrites(TimeSpan.FromSeconds(30)));
        var entry = Assert.Single(producer.EntryPaths());
        var damaged = File.ReadAllBytes(entry);
        damaged[^1] ^= 1;
        File.WriteAllBytes(entry, damaged);
        var player = new SdfMeshStore(scratch.PathOf("install"), packageDirectory: producer.Directory);
        Assert.False(player.TryRead(Identity, Geometry, out _, out _, out var refusal));
        Assert.NotNull(refusal);
        Assert.False(player.Holds(Identity, Geometry));
        Assert.True(player.Write(Identity, Geometry, null, []));
        Assert.True(player.Holds(Identity, Geometry));
        Assert.True(player.TryRead(Identity, Geometry, out _, out _, out var why), why);
        Assert.Equal(damaged, File.ReadAllBytes(entry));
    }

    private sealed class Messages : Puck.Abstractions.IEngineDiagnosticSink {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Lines = new();
        public void WriteLine(string source, string? value) {
            if (value?.StartsWith("[sdf.mesh-store]", StringComparison.Ordinal) == true) { Lines.Enqueue(value); }
        }
    }

    [Fact]
    public void AShortVolumeReportsEachSkippedMeshButOnlyOnePauseAndRecovery() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-reserve-");
        var clock = VirtualClock.ForDevice();
        var space = new Puck.Hosting.HostVolumeReading(TotalBytes: 256L << 30, AvailableBytes: 14L << 30);
        var store = new SdfMeshStore(scratch.PathOf("meshes"), readVolume: _ => space, time: clock);
        var messages = new Messages();
        using var capture = Puck.Abstractions.EngineDiagnostics.Capture(messages);
        var identity = SdfMeshStore.IdentityOf(new SdfKernelSet(SdfKernelSet.Kernels.Select(
            kernel => new ReadOnlyMemory<byte>([((byte)kernel)])).ToArray()));
        store.Record(identity);
        Assert.False(store.Write(identity.Value, Geometry, Mesh(), []));
        Assert.False(store.Write(identity.Value, Geometry, Mesh(), []));
        Assert.True(SdfMeshStore.WaitForWrites(TimeSpan.FromSeconds(30)));
        Assert.Empty(store.EntryPaths());
        Assert.False(Directory.Exists(store.SetDirectoryOf(identity.Value)));
        Assert.Contains("below the volume reserve", store.ExplainMisses(identity));
        Assert.Contains("store-finished-skipped=2 ", store.DescribeReads());
        Assert.Contains("store-volume-shortfall=2147483648B", store.DescribeReads());
        Assert.Contains("store-writes-dropped=0 ", store.DescribeReads());
        Assert.Contains("writes paused", Assert.Single(messages.Lines));
        space = space with { AvailableBytes = 17L << 30 };
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.True(store.Write(identity.Value, Geometry, Mesh(), []));
        Assert.True(SdfMeshStore.WaitForWrites(TimeSpan.FromSeconds(30)));
        Assert.Single(store.EntryPaths());
        Assert.Contains("store-finished-written=1 ", store.DescribeReads());
        Assert.Contains("store-volume-shortfall=0B", store.DescribeReads());
        Assert.Collection(messages.Lines, line => Assert.Contains("writes paused", line),
            line => Assert.Contains("writes resumed", line));
    }

    [Fact]
    public void PaletteRegistrationNeverChangesStoredBytesAndLoadsIntoTheReadersPalette() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));

        foreach (var chunked in new[] { false, true }) {
            byte[]? first = null;

            foreach (var palette in new[] { new[] { 4, 9 }, new[] { 900, 300 }, new[] { 1, 2 } }) {
                // Zero is deliberately outside the palette. It must not collide with canonical place zero.
                var original = Mesh();
                var piece = new SdfMesh(positions: original.Positions, indices: original.Indices, normals: original.Normals, triangleMaterials: new uint[] { ((uint)palette[0]), 0 }) {
                    Levels = [new SdfMeshLevel(Error: Level().Error, Indices: LevelIndices, TriangleMaterials: new uint[] { ((uint)palette[1]) })],
                };
                var source = (chunked ? SdfMeshChunks.Join(chunks: [piece, piece]) : piece);

                Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: palette, mesh: source));
                var bytes = File.ReadAllBytes(path: Assert.Single(collection: store.EntryPaths()));

                if (first is null) { first = bytes; } else { Assert.Equal(actual: bytes, expected: first); }
                using var library = new SdfMeshLibrary(store: store);

                Assert.True(condition: library.TryLoad(Identity, Geometry, palette, out var loaded, out _, out _));
                Assert.NotNull(@object: loaded);
                Assert.Equal(source.TriangleMaterials.ToArray(), loaded.TriangleMaterials.ToArray());
                var read = (chunked ? loaded.Chunks[0] : loaded);

                Assert.Equal(piece.LevelMaterials(level: 1).ToArray(), read.LevelMaterials(level: 1).ToArray());
                loaded.Release();
            }
        }
    }
    [Fact]
    public void AnEmptyBakeSurvivesAFreshLibraryWithoutBakingAgain() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var writer = new SdfMeshLibrary(store: store);

        writer.StoreEmpty(geometry: Geometry, identity: Identity, persist: true);
        Assert.True(condition: store.TryRead(geometry: Geometry, identity: Identity, materials: out var palette, mesh: out var stored, refusal: out var refusal));
        Assert.Null(@object: stored);
        Assert.Null(@object: refusal);
        Assert.Empty(collection: palette);
        var reader = new SdfMeshLibrary(store: store);

        Assert.True(condition: reader.TryLoad(Identity, Geometry, [4, 9], out var loaded, out _, out _));
        Assert.Null(@object: loaded);
        Assert.True(condition: reader.HoldsEmpty(geometry: Geometry, identity: Identity));
        // An empty result is the identity's that found it.
        Assert.False(condition: reader.HoldsEmpty(geometry: Geometry, identity: (Identity + 1)));
        Assert.False(condition: reader.TryLoad((Identity + 1), Geometry, [], out _, out _, out _));
        _ = Assert.Throws<ArgumentException>(testCode: () => store.Write(geometry: Geometry, identity: Identity, materials: [4], mesh: null));
    }
    [Fact]
    public void ARepeatedLibraryLoadSharesItsDecodeAndRetriesAMiss() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var library = new SdfMeshLibrary(store: store);

        Assert.False(condition: library.TryLoad(Identity, Geometry, [4, 9], out _, out _, out _));
        Assert.True(condition: store.Write(Identity, Geometry, Mesh(), [4, 9]));
        Assert.True(condition: library.TryLoad(Identity, Geometry, [4, 9], out var first, out _, out _));
        File.Delete(path: Entry(geometry: Geometry, store: store));
        Assert.True(condition: library.TryLoad(Identity, Geometry, [4, 9], out var again, out _, out _));
        Assert.Same(actual: again, expected: first);
        Assert.False(condition: library.TryLoad((Identity + 1), Geometry, [4, 9], out _, out _, out _));
    }
    [Fact]
    public void AWrittenMeshReadsBackExactlyUnderItsIdentityAndGeometryAlone() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var mesh = Mesh() with { BakeCell = new Vector3(x: 0.01f, y: 0.02f, z: 0.03f), Levels = [Level()] };

        // An empty store holds nothing and has made no directory.
        Assert.False(condition: store.Contains(geometry: Geometry, identity: Identity));
        Assert.False(condition: store.TryRead(geometry: Geometry, identity: Identity, materials: out _, mesh: out _, refusal: out var absent));
        Assert.Null(@object: absent);
        Assert.False(condition: Directory.Exists(path: store.Directory));

        Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [4, 9], mesh: mesh));
        Assert.True(condition: store.Contains(geometry: Geometry, identity: Identity));
        Assert.True(condition: store.TryRead(geometry: Geometry, identity: Identity, materials: out var materials, mesh: out var read, refusal: out _));
        Assert.NotNull(@object: read);
        Assert.Equal(actual: materials, expected: [0, 1]);
        Assert.Equal(expected: mesh.Positions.ToArray(), actual: read.Positions.ToArray());
        Assert.Equal(expected: mesh.Normals.ToArray(), actual: read.Normals.ToArray());
        Assert.Equal(expected: mesh.Indices.ToArray(), actual: read.Indices.ToArray());
        Assert.Equal(expected: new uint[] { 0, 1 }, actual: read.TriangleMaterials.ToArray());
        Assert.Equal(mesh.BakeCell, read.BakeCell);

        var level = Assert.Single(collection: read.Levels);

        Assert.Equal(expected: LevelIndices, actual: read.LevelIndices(level: 1).ToArray());
        Assert.Equal(expected: new uint[] { 1 }, actual: read.LevelMaterials(level: 1).ToArray());
        Assert.Equal(expected: Level().Error, actual: level.Error);

        // Another bake, another surface, or the same surface in a slot's frame reads nothing.
        Assert.False(condition: store.Contains(geometry: Geometry, identity: (Identity + 1)));
        Assert.False(condition: store.Contains(geometry: (Geometry with { Hash = (Geometry.Hash + 1) }), identity: Identity));
        Assert.False(condition: store.Contains(geometry: (Geometry with { Dynamic = true }), identity: Identity));
    }
    [Fact]
    public void AReadTheAccountHasNoWorkspaceForIsAMissThatKeepsTheEntry() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var account = new Puck.Hosting.Jobs.MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L << 30));
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes")) { Account = account, WorkspacePatience = TimeSpan.FromMilliseconds(milliseconds: 50) };

        Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [4, 9], mesh: Mesh()));

        // The host pool has no room and another job was admitted alone: the read reserves nothing, so it allocates
        // nothing, misses and says why, and the sound entry stays where it was.
        account.SetBudget(bytes: account.Headroom);

        using (var other = account.CreateOwner(memoryClass: Puck.Abstractions.Memory.MemoryClass.Workspace, name: "bake")) {
            Assert.True(condition: other.TryReserveWithin(patience: TimeSpan.Zero, peak: (1L << 20), reason: new Puck.Abstractions.Waiting.WaitReason(Subsystem: "law", WaitsFor: "room")));
            Assert.False(condition: store.TryRead(geometry: Geometry, identity: Identity, materials: out _, mesh: out _, refusal: out var refusal));
            Assert.EndsWith(actualString: refusal, expectedEndString: SdfMeshStore.WorkspaceRefusal);
            Assert.Equal(expected: ((1L << 20), 0L), actual: (account.ReadAdmission(pool: Puck.Abstractions.Memory.PhysicalMemory.Host).Promised, account.ReadAdmission(pool: Puck.Abstractions.Memory.PhysicalMemory.Host).Held));
            Assert.True(condition: File.Exists(path: Entry(geometry: Geometry, store: store)));
        }
        // With the other job gone the same read is admitted alone and takes the mesh.
        Assert.True(condition: store.TryRead(geometry: Geometry, identity: Identity, materials: out _, mesh: out var mesh, refusal: out _));
        Assert.Equal(expected: Mesh().Positions.ToArray(), actual: mesh!.Positions.ToArray());
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: Puck.Abstractions.Memory.PhysicalMemory.Host).Promised);
    }
    [Fact]
    public void ADamagedEntryIsRefusedByNameAndDeleted() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var other = (Geometry with { Hash = 99 });

        Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [4, 9], mesh: Mesh()));
        Assert.True(condition: store.Write(geometry: other, identity: Identity, materials: [], mesh: Mesh()));

        var path = Entry(geometry: Geometry, store: store);
        var sound = File.ReadAllBytes(path: path);

        // Each damage the store meets, with the refusal it names.
        (string Refusal, byte[] Bytes)[] damages = [
            ("is truncated", sound[..20]),
            ("fails its checksum", Flip(at: 60, bytes: sound)),
            ("is not a mesh entry of this format", Resealed(bytes: sound, edit: static body => body[0] ^= 1)),
            ("holds another geometry's mesh", File.ReadAllBytes(path: Entry(geometry: other, store: store))),
            ("holds invalid compressed mesh data", Resealed(bytes: sound, edit: static body => BinaryPrimitives.WriteInt32LittleEndian(destination: body[24..], value: -1))),
            ("holds invalid compressed mesh data", Resealed(bytes: sound, edit: static body => BinaryPrimitives.WriteInt32LittleEndian(destination: body[24..], value: int.MaxValue))),
            ("holds invalid compressed mesh data", Resealed(bytes: sound, edit: static body => body[28..].Clear())),
        ];

        foreach (var (refusal, bytes) in damages) {
            File.WriteAllBytes(bytes: bytes, path: path);

            Assert.False(condition: store.TryRead(geometry: Geometry, identity: Identity, materials: out _, mesh: out _, refusal: out var why));
            Assert.Contains(actualString: why, expectedSubstring: refusal);
            Assert.False(condition: File.Exists(path: path));
        }

        // An entry the file system will not read is refused and kept: a directory stands where it would be.
        _ = Directory.CreateDirectory(path: path);

        Assert.False(condition: store.TryRead(geometry: Geometry, identity: Identity, materials: out _, mesh: out _, refusal: out var unreadable));
        Assert.Contains(actualString: unreadable, expectedSubstring: "cannot read");
        // Nor will it write there; the store is a cache, and says so rather than throwing.
        Assert.False(condition: store.Write(geometry: Geometry, identity: Identity, materials: [], mesh: Mesh()));
        Assert.True(condition: Directory.Exists(path: path));
        Assert.Contains("store-finished-failed=1 ", store.DescribeReads());
    }
    // The store codes every position on its whole mesh's vertex grid (SdfMeshVertexGrid), whatever the mesh's bake cell:
    // a decoded position lies within one step of the grid of the original, a step on each axis.
    private static float GridStep(SdfMesh mesh) => (mesh.VertexGrid.Half.Length() / SdfMeshVertexGrid.CodeScale);

    [Fact]
    public void CompactStreamsPreserveTopologySkinAndPositionsWithinTheGridAcrossChunks() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var positions = Enumerable.Range(count: 300, start: 0).Select(selector: index => new Vector3(x: (index * 0.017123f), y: (MathF.Sin(x: index) * 0.43f), z: (MathF.Cos(x: index) * 0.37f))).ToArray();
        var normals = positions.Select(selector: position => Vector3.Normalize(value: (position + new Vector3(value: 0.2f)))).ToArray();
        var indices = Enumerable.Range(count: 300, start: 0).Select(selector: index => ((uint)index)).ToArray();
        var palette = Enumerable.Range(count: 100, start: 0).Select(selector: index => ((uint)(index % 3))).ToArray();
        var mesh = new SdfMesh(positions, indices, normals, palette,
            new SdfMeshMember[] { new(2, new Vector3(value: 0.3f), Quaternion.Identity) },
            Enumerable.Range(count: 300, start: 0).Select(selector: index => (((index % 2) == 0) ? (byte)0 : SdfMesh.NoMember)).ToArray()) {
            BakeCell = new Vector3(value: 0.1f),
            Levels = [new SdfMeshLevel(indices.AsMemory(length: 30, start: 0), palette.AsMemory(length: 10, start: 0), 0.2f)],
        };

        foreach (var cell in new[] { new Vector3(value: 0.1f), new Vector3(value: 0.0001f), Vector3.Zero }) {
            var source = mesh with { BakeCell = cell };

            Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [3, 7], mesh: source));
            Assert.True(condition: store.TryRead(geometry: Geometry, identity: Identity, materials: out _, mesh: out var decoded, refusal: out _));
            Assert.NotNull(@object: decoded);
            Assert.Equal(expected: cell, actual: decoded.BakeCell);
            using var held = decoded.Hold();
            for (var index = 0; (index < positions.Length); index++) {
                Assert.InRange(Vector3.Distance(value1: positions[index], value2: held.Positions.Span[index]), 0f, GridStep(mesh: source));
                Assert.InRange(Vector3.Distance(value1: normals[index], value2: held.Normals.Span[index]), 0f, 0.0001f);
            }
            Assert.Equal(indices, decoded.Indices.ToArray());
            Assert.Equal(palette, decoded.TriangleMaterials.ToArray());
            Assert.Equal(mesh.Members.ToArray(), decoded.Members.ToArray());
            Assert.Equal(mesh.VertexMembers.ToArray(), decoded.VertexMembers.ToArray());
            Assert.Equal(mesh.LevelIndices(level: 1).ToArray(), decoded.LevelIndices(level: 1).ToArray());
        }
        var authored = new SdfMesh(positions.AsMemory(length: 3, start: 0), new uint[] { 0, 2, 1 },
            new Vector3[] { Vector3.Zero, new(x: 2, y: 3, z: 4), Vector3.UnitX }, new uint[] { uint.MaxValue });
        var chunks = SdfMeshChunks.Join(chunks: [authored, authored]);

        Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [], mesh: chunks));
        Assert.True(condition: store.TryRead(geometry: Geometry, identity: Identity, materials: out _, mesh: out var joined, refusal: out _));
        Assert.NotNull(@object: joined);
        Assert.Equal(2, joined.Chunks.Count);
        // A stored normal is its octahedral word: a unit direction, and +z for a zero normal.
        Assert.Equal(authored.Normals.ToArray().Select(selector: SdfMeshVertexGrid.ConformNormal).ToArray(), joined.Chunks[0].Normals.ToArray());
        Assert.Equal(authored.TriangleMaterials.ToArray(), joined.Chunks[1].TriangleMaterials.ToArray());
    }
    [InlineData(0.1f)]
    [InlineData(0.0001f)]
    [InlineData(0f)]
    [Theory]
    public void ChunkSeamsUseOneGridAndEveryPieceDecodesWithinItsStep(float secondCell) {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var shared = new Vector3(x: 0.371234f, y: -0.219876f, z: 0.517293f);
        // The common vertex is not a bound on either piece. Independently rounded grids disagree here.
        var first = new SdfMesh(new Vector3[] { new(value: -1f), new(value: 2f), shared }, new uint[] { 0, 1, 2 }) { BakeCell = new Vector3(value: 0.1f) };
        var second = new SdfMesh(new Vector3[] { new(value: -2f), new(value: 3f), shared }, new uint[] { 0, 1, 2 }) { BakeCell = new Vector3(value: secondCell) };
        var source = SdfMeshChunks.Join(chunks: [first, second]);

        Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [], mesh: source));
        Assert.True(condition: store.TryRead(geometry: Geometry, identity: Identity, materials: out _, mesh: out var decoded, refusal: out _));
        Assert.NotNull(@object: decoded);
        Assert.Equal(decoded.Chunks[0].Positions.Span[2], decoded.Chunks[1].Positions.Span[2]);
        for (var chunk = 0; (chunk < source.Chunks.Count); chunk++) {
            using var original = source.Chunks[chunk].Hold();
            using var read = decoded.Chunks[chunk].Hold();

            Assert.Equal(original.Indices.ToArray(), read.Indices.ToArray());
            for (var vertex = 0; (vertex < original.Positions.Length); vertex++) {
                Assert.InRange(Vector3.Distance(value1: original.Positions.Span[vertex], value2: read.Positions.Span[vertex]), 0f, GridStep(mesh: source));
            }
        }
    }
    [InlineData(65536)]
    [InlineData(65537)]
    [Theory]
    public void IndexWidthsPreserveTheirBoundaryVertex(int vertices) {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var positions = new Vector3[vertices];

        positions[^1] = Vector3.UnitY;
        var mesh = new SdfMesh(positions, new uint[] { 0, 1, ((uint)(vertices - 1)) });

        Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [], mesh: mesh));
        Assert.True(condition: store.TryRead(geometry: Geometry, identity: Identity, materials: out _, mesh: out var read, refusal: out _));
        Assert.NotNull(@object: read);
        Assert.Equal(mesh.Indices.ToArray(), read.Indices.ToArray());
        Assert.Equal(positions, read.Positions.ToArray());
        Assert.Empty(collection: read.Normals.ToArray());
        Assert.Empty(collection: read.TriangleMaterials.ToArray());
    }
    [Fact]
    public void AWritePastTheCapacityRemovesTheLeastRecentlyUsedEntries() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var directory = scratch.PathOf(name: "meshes");
        var entry = File.ReadAllBytes(path: WrittenEntry(directory: scratch.PathOf(name: "sizing")));
        var old = DateTime.UtcNow.AddHours(value: -1);

        // Two entries a build that kept them in no set left, the older first, each a set of its own, and a file that is
        // no entry.
        _ = Directory.CreateDirectory(path: directory);
        File.WriteAllBytes(bytes: entry, path: Path.Combine(path1: directory, path2: "older.mesh"));
        File.SetLastWriteTimeUtc(lastWriteTimeUtc: old, path: Path.Combine(path1: directory, path2: "older.mesh"));
        File.WriteAllBytes(bytes: entry, path: Path.Combine(path1: directory, path2: "newer.mesh"));
        File.SetLastWriteTimeUtc(lastWriteTimeUtc: old.AddMinutes(value: 1), path: Path.Combine(path1: directory, path2: "newer.mesh"));
        File.WriteAllText(contents: "notes", path: Path.Combine(path1: directory, path2: "notes.txt"));

        // Room for two entries and the low-water margin a trim leaves (CacheBound.LowWater): the write keeps itself and the
        // more recent of the two.
        var store = new SdfMeshStore(capacityBytes: (2 * entry.Length) + (entry.Length / 2), directory: directory) { RetainedSets = 0 };

        Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [], mesh: Mesh()));
        // The bound is enforced on the store's writer once the entry stands.
        Assert.True(condition: SdfMeshStore.WaitForWrites(timeout: TimeSpan.FromSeconds(seconds: 30)));
        Assert.True(condition: store.Contains(geometry: Geometry, identity: Identity));
        Assert.False(condition: File.Exists(path: Path.Combine(path1: directory, path2: "older.mesh")));
        Assert.True(condition: File.Exists(path: Path.Combine(path1: directory, path2: "newer.mesh")));
        Assert.True(condition: File.Exists(path: Path.Combine(path1: directory, path2: "notes.txt")));
    }
    // Each identity's entries are one set, removed whole, least recently used first, whose last use is its most recently
    // used entry's: a set another World is loading or baking (an entry of it stamped just now) stays whole beside a write,
    // where entry by entry its older entries would go, and the set that goes, goes entire.
    [Fact]
    public void AWritePastTheCapacityRemovesWholeSetsLeastRecentlyUsedFirst() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var directory = scratch.PathOf(name: "meshes");
        var entry = File.ReadAllBytes(path: WrittenEntry(directory: scratch.PathOf(name: "sizing")));
        var store = new SdfMeshStore(capacityBytes: (3 * entry.Length) + (entry.Length / 2), directory: directory) { RetainedSets = 0 };
        var now = DateTime.UtcNow;
        var active = store.SetDirectoryOf(identity: 1);
        var idle = store.SetDirectoryOf(identity: 2);

        void Place(string set, string name, int minutesAgo) {
            var path = Path.Combine(path1: set, path2: name);

            _ = Directory.CreateDirectory(path: set);
            File.WriteAllBytes(bytes: entry, path: path);
            File.SetLastWriteTimeUtc(lastWriteTimeUtc: now.AddMinutes(value: -minutesAgo), path: path);
        }

        // The active set's oldest entry is older than either of the idle set's, but one of its entries was just read.
        Place(minutesAgo: 60, name: "a.mesh", set: active);
        Place(minutesAgo: 1, name: "b.mesh", set: active);
        Place(minutesAgo: 30, name: "c.mesh", set: idle);
        Place(minutesAgo: 20, name: "d.mesh", set: idle);

        Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [], mesh: Mesh()));
        Assert.True(condition: SdfMeshStore.WaitForWrites(timeout: TimeSpan.FromSeconds(seconds: 30)));
        Assert.True(condition: store.Contains(geometry: Geometry, identity: Identity));
        Assert.True(condition: File.Exists(path: Path.Combine(path1: active, path2: "a.mesh")));
        Assert.True(condition: File.Exists(path: Path.Combine(path1: active, path2: "b.mesh")));
        Assert.False(condition: Directory.Exists(path: idle));
        Assert.Equal(expected: 3, actual: store.EntryPaths().Count);
    }
    // The set a write belongs to stays whatever its stamps; when it alone holds more than the capacity, its own least
    // recently used entries go, and the one just written stays.
    [Fact]
    public void ASetLargerThanTheCapacityKeepsItsMostRecentlyUsedEntries() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var directory = scratch.PathOf(name: "meshes");
        var entry = File.ReadAllBytes(path: WrittenEntry(directory: scratch.PathOf(name: "sizing")));
        var store = new SdfMeshStore(capacityBytes: (2 * entry.Length) + (entry.Length / 2), directory: directory) { RetainedSets = 0 };
        var own = store.SetDirectoryOf(identity: Identity);
        var now = DateTime.UtcNow;

        _ = Directory.CreateDirectory(path: own);
        foreach (var (name, minutesAgo) in ((ReadOnlySpan<(string, int)>)[("older.mesh", 60), ("newer.mesh", 30)])) {
            File.WriteAllBytes(bytes: entry, path: Path.Combine(path1: own, path2: name));
            File.SetLastWriteTimeUtc(lastWriteTimeUtc: now.AddMinutes(value: -minutesAgo), path: Path.Combine(path1: own, path2: name));
        }

        Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [], mesh: Mesh()));
        Assert.True(condition: SdfMeshStore.WaitForWrites(timeout: TimeSpan.FromSeconds(seconds: 30)));
        Assert.True(condition: store.Contains(geometry: Geometry, identity: Identity));
        Assert.False(condition: File.Exists(path: Path.Combine(path1: own, path2: "older.mesh")));
        Assert.True(condition: File.Exists(path: Path.Combine(path1: own, path2: "newer.mesh")));
    }
    // The sets a machine used last stay whole however far past the byte bound a newer build's bake takes the store: the
    // bytes decide only among the sets older than the retained ones.
    [Fact]
    public void AWritePastTheCapacityKeepsTheMostRecentlyUsedSetsWhole() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var directory = scratch.PathOf(name: "meshes");
        var entry = File.ReadAllBytes(path: WrittenEntry(directory: scratch.PathOf(name: "sizing")));
        // Room for one entry: every set but the writer's is past the bytes.
        var store = new SdfMeshStore(capacityBytes: (entry.Length + (entry.Length / 2)), directory: directory) { RetainedSets = 2 };
        var now = DateTime.UtcNow;
        var bootedLast = store.SetDirectoryOf(identity: 1);
        var older = store.SetDirectoryOf(identity: 2);

        foreach (var (set, minutesAgo) in ((ReadOnlySpan<(string, int)>)[(bootedLast, 5), (older, 50)])) {
            _ = Directory.CreateDirectory(path: set);
            foreach (var name in ((ReadOnlySpan<string>)["a.mesh", "b.mesh"])) {
                File.WriteAllBytes(bytes: entry, path: Path.Combine(path1: set, path2: name));
                File.SetLastWriteTimeUtc(lastWriteTimeUtc: now.AddMinutes(value: -minutesAgo), path: Path.Combine(path1: set, path2: name));
            }
        }

        Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [], mesh: Mesh()));
        Assert.True(condition: SdfMeshStore.WaitForWrites(timeout: TimeSpan.FromSeconds(seconds: 30)));
        Assert.True(condition: store.Contains(geometry: Geometry, identity: Identity));
        Assert.True(condition: File.Exists(path: Path.Combine(path1: bootedLast, path2: "a.mesh")));
        Assert.True(condition: File.Exists(path: Path.Combine(path1: bootedLast, path2: "b.mesh")));
        Assert.False(condition: Directory.Exists(path: older));
    }
    [Fact]
    public void ABakesIdentityMovesWithItsKernelsAndNothingElse() {
        var bytes = SdfKernelSet.Kernels.Select(selector: static kernel => new ReadOnlyMemory<byte>(array: [((byte)kernel)])).ToArray();
        var identity = SdfMeshStore.IdentityOf(kernels: new SdfKernelSet(bytecode: bytes));
        var views = bytes.ToArray();
        var bake = bytes.ToArray();
        var mask = bytes.ToArray();

        views[((int)SdfKernel.Views)] = new byte[] { 200 };
        bake[((int)SdfKernel.MeshBake)] = new byte[] { 200 };
        mask[((int)SdfKernel.MeshBakeMask)] = new byte[] { 200 };

        Assert.True(condition: identity.HasParts);
        Assert.Equal(expected: SdfMeshStore.EntryVersion, actual: identity.EntryVersion);
        Assert.NotEqual(expected: identity.Value, actual: SdfMeshStore.BuildIdentityOf(bakeKernel: identity.BakeKernel, code: identity.Code, entryVersion: "PUCKTEST", maskKernel: identity.MaskKernel));
        Assert.Throws<ArgumentException>(testCode: () => SdfMeshStore.BuildIdentityOf(bakeKernel: identity.BakeKernel, code: identity.Code, entryVersion: "PUCK", maskKernel: identity.MaskKernel));
        Assert.Equal(expected: string.Empty, actual: new SdfMeshBakeIdentity(value: 5).EntryVersion);
        Assert.Equal(expected: SdfMeshBakeClosure.Current.Hash, actual: identity.Code);
        Assert.Equal(expected: identity.Value, actual: SdfMeshStore.IdentityOf(kernels: new SdfKernelSet(bytecode: views)).Value);
        Assert.NotEqual(expected: identity.Value, actual: SdfMeshStore.IdentityOf(kernels: new SdfKernelSet(bytecode: bake)).Value);
        Assert.NotEqual(expected: identity.Value, actual: SdfMeshStore.IdentityOf(kernels: new SdfKernelSet(bytecode: mask)).Value);
        Assert.Equal(expected: identity.Value, actual: SdfMeshStore.BuildIdentityOf(bakeKernel: identity.BakeKernel, code: identity.Code, entryVersion: identity.EntryVersion, maskKernel: identity.MaskKernel));
        Assert.Throws<ArgumentNullException>(testCode: static () => SdfMeshStore.IdentityOf(kernels: null!));
        Assert.Throws<ArgumentNullException>(testCode: static () => SdfMeshBakeIdentity.Of(code: null!, kernels: null!));
        Assert.Throws<ArgumentOutOfRangeException>(testCode: static () => new SdfMeshStore(capacityBytes: 0, directory: "meshes"));
    }
    [Fact]
    public void AMissNamesThePartOfTheIdentityThatChanged() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var bytes = SdfKernelSet.Kernels.Select(selector: static kernel => new ReadOnlyMemory<byte>(array: [((byte)kernel)])).ToArray();
        var kernels = new SdfKernelSet(bytecode: bytes);
        var first = SdfMeshStore.IdentityOf(kernels: kernels);

        // Nothing recorded: the store names no earlier identity, then records this one.
        Assert.Contains(expectedSubstring: "records no earlier identity", actualString: store.ExplainMisses(identity: first));
        Assert.Contains(expectedSubstring: "unchanged: its set was evicted, or it never stored one (a store of", actualString: store.ExplainMisses(identity: first));
        Assert.True(condition: store.Write(geometry: Geometry, identity: first.Value, materials: [], mesh: Mesh()));
        Assert.Contains(expectedSubstring: "unchanged: geometry new to its set of 1 entries (a store of", actualString: store.ExplainMisses(identity: first));
        Assert.Contains(expectedSubstring: "parts unknown", actualString: store.ExplainMisses(identity: new SdfMeshBakeIdentity(value: 5)));
        store.Record(identity: new SdfMeshBakeIdentity(value: 5));
        Assert.Single(collection: Directory.GetFiles(path: store.Directory, searchPattern: ("*" + SdfMeshStore.IdentityExtension)));

        // An entry-version bump moves the identity to a new key, misses cleanly without refusing or overwriting the earlier
        // entry, and names the version bump as the miss's cause.
        var bumpedBuild = scratch.PathOf(name: "bumped");
        var bumpedVersion = (SdfMeshStore.EntryVersion[..7] + ((SdfMeshStore.EntryVersion[7] == 'Z') ? 'Y' : 'Z'));

        _ = Directory.CreateDirectory(path: bumpedBuild);
        foreach (var dll in Directory.GetFiles(path: AppContext.BaseDirectory, searchPattern: "Puck.*.dll")) {
            var destination = Path.Combine(path1: bumpedBuild, path2: Path.GetFileName(path: dll));

            if (string.Equals(a: Path.GetFileName(path: dll), b: "Puck.SdfVm.dll", comparisonType: StringComparison.Ordinal)) {
                var image = File.ReadAllBytes(path: dll);
                var oldVersion = System.Text.Encoding.ASCII.GetBytes(s: SdfMeshStore.EntryVersion);
                var newVersion = System.Text.Encoding.ASCII.GetBytes(s: bumpedVersion);
                var replaced = 0;

                for (var index = 0; (index <= (image.Length - oldVersion.Length)); index++) {
                    if (image.AsSpan(start: index, length: oldVersion.Length).SequenceEqual(other: oldVersion)) {
                        newVersion.CopyTo(destination: image.AsSpan(start: index, length: newVersion.Length));
                        replaced++;
                    }
                }
                Assert.True(condition: (replaced >= 1));
                File.WriteAllBytes(bytes: image, path: destination);
            } else {
                File.Copy(destFileName: destination, sourceFileName: dll);
            }
        }

        var bumped = SdfMeshBakeIdentity.Of(code: SdfMeshBakeClosure.Of(directory: bumpedBuild), kernels: kernels);

        Assert.Equal(expected: bumpedVersion, actual: bumped.EntryVersion);
        Assert.NotEqual(expected: first.Value, actual: bumped.Value);
        Assert.False(condition: store.TryRead(geometry: Geometry, identity: bumped.Value, materials: out _, mesh: out _, refusal: out var bumpedRefusal));
        Assert.Null(@object: bumpedRefusal);
        Assert.True(condition: store.Contains(geometry: Geometry, identity: first.Value));
        Assert.Equal(
            expected: $"identity {bumped.Value:x32} new since {first.Value:x32}: the entry version ({first.EntryVersion} -> {bumpedVersion}) changed",
            actual: store.ExplainMisses(identity: bumped)
        );
        File.Delete(path: Path.Combine(path1: store.Directory, path2: (bumped.Value.ToString(format: "x32", provider: null) + SdfMeshStore.IdentityExtension)));

        // Another bake kernel is named as the bake kernel, against the identity it shares the code and mask with.
        var rebaked = bytes.ToArray();

        rebaked[((int)SdfKernel.MeshBake)] = new byte[] { 200 };

        var kernelChange = store.ExplainMisses(identity: SdfMeshStore.IdentityOf(kernels: new SdfKernelSet(bytecode: rebaked)));

        Assert.Contains(actualString: kernelChange, expectedSubstring: "the bake kernel's bytecode changed");
        Assert.DoesNotContain(actualString: kernelChange, expectedSubstring: "mask");

        // A recorded identity whose code differs names the code's changed members by assembly: here every member, since
        // the earlier record holds none of them, and a file of another format is passed over.
        var path = Path.Combine(path1: store.Directory, path2: ("0".PadLeft(paddingChar: '0', totalWidth: 32) + SdfMeshStore.IdentityExtension));

        File.WriteAllText(contents: $"puck.mesh-identity.v1\nversion {first.EntryVersion}\ncode {(first.Code + 1):x32}\nmask {first.MaskKernel:x32}\nbake {first.BakeKernel:x32}\n{0:x32} Puck.Gone!Gone.Member`0()Void\n", path: path);
        File.WriteAllText(contents: "another format\n", path: Path.Combine(path1: store.Directory, path2: ("1".PadLeft(paddingChar: '0', totalWidth: 32) + SdfMeshStore.IdentityExtension)));
        File.Delete(path: Path.Combine(path1: store.Directory, path2: (first.Value.ToString(format: "x32", provider: null) + SdfMeshStore.IdentityExtension)));

        var codeChange = store.ExplainMisses(identity: first);

        Assert.Contains(actualString: codeChange, expectedSubstring: "the code,");
        Assert.Contains(actualString: codeChange, expectedSubstring: "Puck.SdfVm");
        Assert.Contains(actualString: codeChange, expectedSubstring: "Puck.Gone 1");
    }
    [Fact]
    public void APeekLeavesTheStoreAsItIsAndAnEntryReadsUnderAnyKey() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));

        Assert.Empty(collection: store.EntryPaths());
        Assert.True(condition: store.Write(geometry: Geometry, identity: Identity, materials: [4, 9], mesh: Mesh()));

        var path = Assert.Single(collection: store.EntryPaths());
        var stamped = DateTime.UtcNow.AddHours(value: -1);

        File.SetLastWriteTimeUtc(lastWriteTimeUtc: stamped, path: path);
        Assert.True(condition: store.TryPeek(geometry: Geometry, identity: Identity, materials: out var materials, mesh: out var mesh, refusal: out _));
        Assert.NotNull(@object: mesh);
        Assert.Equal(actual: materials, expected: [0, 1]);
        Assert.Equal(expected: Mesh().Positions.ToArray(), actual: mesh.Positions.ToArray());
        Assert.Equal(expected: stamped, actual: File.GetLastWriteTimeUtc(path: path));
        Assert.True(condition: SdfMeshStore.TryReadFile(materials: out var any, mesh: out _, path: path));
        Assert.Equal(actual: any, expected: [0, 1]);

        // A damaged entry is refused and stays where it was, and a file that is no entry reads as none.
        File.WriteAllBytes(bytes: File.ReadAllBytes(path: path)[..20], path: path);
        Assert.False(condition: store.TryPeek(geometry: Geometry, identity: Identity, materials: out _, mesh: out _, refusal: out var why));
        Assert.Contains(actualString: why, expectedSubstring: "is truncated");
        Assert.True(condition: File.Exists(path: path));
        Assert.False(condition: SdfMeshStore.TryReadFile(materials: out _, mesh: out _, path: path));
        Assert.False(condition: SdfMeshStore.TryReadFile(materials: out _, mesh: out _, path: scratch.PathOf(name: "absent.mesh")));
    }
    [Fact]
    public void ABakesCodeIsTheClosureOfWhatItRunsReadFromItsBuild() {
        var closure = SdfMeshBakeClosure.Of(directory: AppContext.BaseDirectory);
        var members = closure.Members.Keys;

        Assert.Equal(expected: SdfMeshBakeClosure.Current.Hash, actual: closure.Hash);
        // The bake's own code, the contouring it calls, and the maths that calls into: each a member, and its layouts.
        Assert.Contains(collection: members, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake."));
        Assert.Contains(collection: members, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SignedDistance!Puck.SignedDistance.Baking.SdfDualContouring."));
        Assert.Contains(collection: members, filter: static member => member.EndsWith(comparisonType: StringComparison.Ordinal, value: " [layout]"));
        // What holds meshes rather than makes them, and the renderer's other passes, are not.
        Assert.DoesNotContain(collection: members, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm!Puck.SdfVm.SdfMeshLibrary"));
        Assert.DoesNotContain(collection: members, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm!Puck.SdfVm.SdfMeshIrradiance"));
        Assert.DoesNotContain(collection: members, filter: static member => member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.Abstractions!Puck.Abstractions.CacheRetention"));

        var edited = closure.Members.ToDictionary();
        var first = members.First();

        edited[first] += 1;
        edited.Remove(key: members.Last());
        edited["Puck.Gone!Gone.Member"] = 1;
        Assert.Equal(expected: new[] { first, members.Last(), "Puck.Gone!Gone.Member" }.Order(comparer: StringComparer.Ordinal), actual: SdfMeshBakeClosure.Changed(earlier: edited, members: closure.Members));
        Assert.Empty(collection: SdfMeshBakeClosure.Changed(earlier: closure.Members, members: closure.Members));

        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");

        _ = Assert.Throws<FileNotFoundException>(testCode: () => SdfMeshBakeClosure.Of(directory: scratch.RootPath));
    }

    // A two-triangle mesh with normals and triangle materials, as a bake meshes one.
    internal static SdfMesh Mesh() => new(
        indices: new uint[] { 0, 1, 2, 0, 2, 1 },
        normals: new Vector3[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ },
        positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
        triangleMaterials: new uint[] { 4u, 9u }
    );

    private static SdfMeshLevel Level() => new(Error: 0.25f, Indices: LevelIndices, TriangleMaterials: new uint[] { 9u });
    private static readonly uint[] LevelIndices = [0, 1, 2];
    // The file an entry is kept in: the name a write of it to a store of its own takes.
    private static string Entry(SdfMeshStore store, SdfMeshGeometry geometry) {
        var probe = new SdfMeshStore(directory: Path.Combine(path1: store.Directory, path2: "probe"));

        _ = probe.Write(geometry: geometry, identity: Identity, materials: [], mesh: Mesh());

        var name = Path.GetFileName(path: Directory.GetFiles(path: probe.Directory, searchOption: SearchOption.AllDirectories, searchPattern: "*").Single());

        // The write's bound is enforced on the store's writer, which lists the probe's directory.
        Assert.True(condition: SdfMeshStore.WaitForWrites(timeout: TimeSpan.FromSeconds(seconds: 30)));
        ConfinedDirectory.RemoveTree(path: probe.Directory);

        return Path.Combine(path1: store.SetDirectoryOf(identity: Identity), path2: name);
    }
    private static string WrittenEntry(string directory) {
        var store = new SdfMeshStore(directory: directory);

        _ = store.Write(geometry: Geometry, identity: Identity, materials: [], mesh: Mesh());

        return Directory.GetFiles(path: directory, searchOption: SearchOption.AllDirectories, searchPattern: "*").Single();
    }
    private static byte[] Flip(byte[] bytes, int at) {
        var flipped = bytes.ToArray();

        flipped[at] ^= 0x40;

        return flipped;
    }
    // The entry with its body edited and its checksum made good again, so the edit itself is what the store judges.
    private static byte[] Resealed(byte[] bytes, SpanAction edit) {
        var resealed = bytes.ToArray();
        var body = resealed.AsSpan(length: (resealed.Length - 16), start: 0);

        edit(body: body);
        BinaryPrimitives.WriteUInt128LittleEndian(destination: resealed.AsSpan(start: body.Length), value: XxHash128.HashToUInt128(source: body));

        return resealed;
    }

    private delegate void SpanAction(Span<byte> body);
}
