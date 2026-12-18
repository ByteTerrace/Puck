using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Puck.Abstractions;
using Puck.Abstractions.Machines;
using Puck.Assets;
using Puck.Confinement;

namespace Puck.World;

internal sealed record CompiledWorldRelease(WorldDefinition Drawn, string ContentPin, HashSet<string> Passed) {
    internal static ChunkCode Code { get; } = ChunkCode.Parse("ADMT");
}

public static partial class WorldDefinitionFileSource {
    /// <summary>Binds an assembled compiled world to its shipped documents and records the portable
    /// validation results of the exact DEFN a player will read. Returns that definition for packaging.</summary>
    /// <param name="path">The assembled document, after all imports have been written.</param>
    /// <param name="catalog">The assembly's catalog.</param>
    /// <param name="definition">The definition for the package's pipeline scan.</param>
    /// <param name="reason">The refusal, or empty on success.</param>
    /// <returns>Whether the compiled product could be read and bound.</returns>
    public static bool TryBindRelease(string path, IMachineValidationCatalog catalog,
        [NotNullWhen(true)] out WorldDefinition? definition, out string reason) {
        ArgumentNullException.ThrowIfNull(catalog);
        definition = null;
        var sidecar = CompiledWorld.Beside(path);
        try {
            if (!CompiledWorld.TryDecode(File.ReadAllBytes(sidecar), out var header, out var container, out reason)) { return false; }
            if (!container.TryFind(DefinitionChunk.Instance.Code, out var product) ||
                !header.SharesBuild(new(CompiledWorld.EngineBuild, catalog.CompositionFingerprint, default, WorldDefinitionLoader.BootInstanceName))) {
                reason = "compiled world has no DEFN for this build, catalog and boot instance";
                return false;
            }
            var directory = WorldDocumentPaths.DirectoryOf(path);
            var context = new CompiledWorldContext(static () => throw new InvalidDataException("DEFN requested its source"),
                directory, header.InstanceIdentity, path, path) { DrawKeys = WorldDrawSampler.Preview };
            if (!DefinitionChunk.Instance.TryLoad(context, product.Payload, out reason)) { return false; }
            var drawn = context.RequireDrawn() with { ReadFromFile = true };
            var bytes = File.ReadAllBytes(path);
            if (!TryComposeGraph(DirectoryDocuments, PuckPaths.Normalize(path), bytes, parse: false, out var tree,
                out var image, out var chain, out reason, header.CatalogFingerprint, catalog, origins: null, retainRoot: false)) {
                return false;
            }
            var composed = image ?? (tree is null ? bytes : Compact(tree, out _));
            var sourceHash = AssetContentHash.Compute(composed);
            if (header.SourceHash != sourceHash) {
                reason = "the shipped documents compose to different bytes than the compiled world's source";
                return false;
            }
            var writer = new ArrayBufferWriter<byte>();
            writer.WriteUInt64(sourceHash.Value);
            writer.WriteUInt64(product.Hash.Value);
            chain ??= [new WorldComposedLink(path, bytes)];
            writer.WriteVarUInt(checked((uint)chain.Count));
            foreach (var link in chain) {
                writer.WriteText(PuckPaths.Relative(directory, link.Path));
                writer.Write(link.Digest);
            }
            var passed = WorldDefinitionValidator.ProveSections(drawn);
            writer.WriteVarUInt(checked((uint)passed.Length));
            foreach (var name in passed) { writer.WriteText(name); }
            WriteSourceMembers(writer, composed);
            var evidence = new ContainerChunk(CompiledWorldRelease.Code, 1, writer.WrittenMemory);
            AtomicFile.WriteAllBytes(sidecar, CompiledWorld.Encode(header,
                [.. container.Chunks.Where(chunk => chunk.Code != evidence.Code), evidence]));
            definition = drawn;
            return true;
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) {
            reason = error.Message;
            return false;
        }
    }

    private static void WriteSourceMembers(ArrayBufferWriter<byte> writer, byte[] composed) {
        var text = FileContent.Utf8(composed).Span;
        var members = MembersOf(text);
        if (members is null || !DistinctNames(members)) { members = []; }
        var reusable = members.Where(Reusable).ToArray();
        writer.WriteVarUInt(checked((uint)reusable.Length));
        var shades = ShadeDigest(text, members);
        writer.WriteByte(shades is null ? (byte)0 : (byte)1);
        if (shades is not null) { writer.Write(shades); }
        foreach (var member in reusable) {
            writer.WriteText(member.Name);
            writer.Write(SHA256.HashData(text.Slice(member.Start, member.Length)));
        }
    }

    internal static void RestoreSourceMembers(ref CanonicalBinaryReader reader, WorldDefinition drawn) {
        using var comparison = WorldDocumentReads.Unrecorded();
        var count = reader.ReadBoundedInt(4096);
        var shades = reader.ReadByte() == 0 ? null : reader.ReadBytes(SHA256.HashSizeInBytes).ToArray();
        for (var i = 0; i < count; i++) {
            var name = reader.ReadText(4096);
            var digest = reader.ReadBytes(SHA256.HashSizeInBytes).ToArray();
            if (WorldDocumentWalker.ReadMember(drawn, name) is { } value) {
                SourceMembers.AddOrUpdate(value, new(name, digest, shades));
            }
        }
    }
}

public sealed partial class CompiledWorldRequest {
    // No user cache, alternate resolver or pathname supplied by the package can select the trust root.
    // ADMT and the header are covered by the same installer pin. Recheck every leaf of the graph the
    // composer saw. Its ordered digests also reproduce the reload pin without another JSON walk.
    internal CompiledWorldRelease? ReadRelease(string path, string instance, string fingerprint, WorldDrawSampler? keys) {
        if (!ReferenceEquals(m_cache.Chunks, CompiledWorldChunks.Standard) || fingerprint != CatalogFingerprint ||
            !WorldDocumentName.IsDocumentFile(path) || !PuckPaths.Comparer.Equals(DocumentPath, Path.GetFullPath(path))) { return null; }
        try {
            using var release = m_cache.Trust.OpenRelease();
            if (release is null) { return null; }
            var sidecar = CompiledWorld.Beside(DocumentPath);
            var bytes = release.Read(sidecar);
            if (bytes.IsEmpty || !CompiledWorld.TryDecode(bytes, out var header, out var container, out _) ||
                header.SourceHash is not { } sourceHash || !header.SharesBuild(new(CompiledWorld.EngineBuild, fingerprint, default, instance)) ||
                !container.TryFind(CompiledWorldRelease.Code, out var evidence) || evidence.Version != 1) { return null; }
            var directory = WorldDocumentPaths.DirectoryOf(DocumentPath);
            var reader = new CanonicalBinaryReader(evidence.Payload.Span);
            if (reader.ReadUInt64() != sourceHash.Value ||
                !container.TryFind(DefinitionChunk.Instance.Code, out var product) || reader.ReadUInt64() != product.Hash.Value) { return null; }
            var count = reader.ReadBoundedInt(65536);
            if (count == 0) { return null; }
            var digests = new byte[count][];
            for (var i = 0; i < count; i++) {
                var file = Path.GetFullPath(reader.ReadText(4096), directory);
                var digest = reader.ReadBytes(SHA256.HashSizeInBytes).ToArray();
                if ((i == 0 && !PuckPaths.Comparer.Equals(file, DocumentPath)) ||
                    !release.Matches(file, Convert.ToHexStringLower(digest)) ||
                    File.Exists(WorldDocumentName.SourceFile(WorldDocumentName.OfDocumentFile(file)))) { return null; }
                digests[i] = digest;
            }
            var passed = new HashSet<string>(StringComparer.Ordinal);
            var sections = reader.ReadBoundedInt(WorldDefinitionValidator.Partitions.Count);
            for (var i = 0; i < sections; i++) { passed.Add(reader.ReadText(4096)); }
            var context = new CompiledWorldContext(static () => throw new InvalidDataException("release needs source"),
                directory, instance, path, DocumentPath) { DrawKeys = keys };
            foreach (var chunk in m_cache.Chunks) {
                if (!container.TryFind(chunk.Code, out var stored) || !CompiledWorldChunks.Holds(chunk, stored, context) ||
                    !chunk.TryLoad(context, stored.Payload, out _)) { return null; }
            }
            var drawn = context.RequireDrawn() with { ReadFromFile = true };
            WorldDefinitionFileSource.RestoreSourceMembers(ref reader, drawn);
            reader.ExpectEnd();
            WorldBootWork.Count(WorldBootWork.Loads);
            WorldBootWork.Count(WorldBootWork.DocumentsRead, count);
            WorldBootWork.Count(WorldBootWork.CompiledHits);
            Resolution = new(sidecar, [.. m_cache.Chunks.Select(static chunk => chunk.Code), evidence.Code], [], null, null);
            var pin = count == 1 ? AssetContentHash.FromDigest(digests[0]).ToString() :
                WorldDefinitionFileSource.HashLengthPrefixedParts(digests);
            return new(drawn, pin, passed);
        } catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) {
            return null;
        }
    }
}
