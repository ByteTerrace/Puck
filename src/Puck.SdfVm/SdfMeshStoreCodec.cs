using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Numerics;
using Puck.Abstractions;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

// Mesh streams use independent attribute planes, delta predicted within each plane, then zlib.
// The envelope checks compressed bytes before allocation; decoded counts are bounded by remaining bytes.
// A published mesh's positions and normals are stored as the mesh region draws them: each position's codes on its
// whole mesh's vertex grid and each normal's octahedral word (SdfMeshVertexGrid), so the entry, the published mesh
// (SdfMesh.NativeCopy conforms to the same grid) and the region agree whichever of them a run met first.
internal static class SdfMeshStoreCodec {
    // The envelope version, checked before decoding. The stage keys also include the reachable codec code.
    internal const ulong Magic = 0x4248534D4B435550ul; // PUCKMSHB
    internal const int HeaderBytes = 28;

    internal const int ChecksumBytes = 16;
    // The position plane widths: a published entry's codes (three bytes hold a code), a checkpoint's exact float bits.
    internal const int CodeWidth = 3;
    internal const int ExactWidth = 4;

    private static int PieceCount(SdfMesh? mesh) => ((mesh is null) ? 0 : ((mesh.Chunks.Count == 0) ? 1 : mesh.Chunks.Count));
    private static SdfMesh PieceAt(SdfMesh mesh, int index) => ((mesh.Chunks.Count == 0) ? mesh : mesh.Chunks[index]);

    // Streams a mesh's entry to the output: its positions coded on its vertex grid, its normals as octahedral words.
    internal static void Encode(Stream output, UInt128 key, SdfMesh? mesh, int[] materials, IAllocator? allocator, IAllocationObserver? owner) {
        var canonical = SdfMeshMaterials.Canonical(materials: materials, mesh: mesh);
        using var payload = new RentedMemoryStream(PayloadSize(mesh, exact: false).Capacity, owner, allocator);
        EncodePlanes(payload, mesh, materials, canonical, exact: false, allocator, owner);
        EncodePayload(output, key, payload.Written);
    }

    // Capture the exact planes before their native storage goes away. The writer compresses them.
    internal static void EncodeExact(Stream payload, SdfMesh? mesh, IAllocator? allocator, IAllocationObserver owner) =>
        EncodePlanes(payload, mesh, [], [], exact: true, allocator, owner);

    private static void EncodePlanes(Stream payload, SdfMesh? mesh, int[] materials, int[] canonical, bool exact,
        IAllocator? allocator, IAllocationObserver? owner) {
        var pieceCount = PieceCount(mesh);
        var grid = mesh?.VertexGrid ?? default;

        using (var writer = new BinaryWriter(payload, System.Text.Encoding.UTF8, leaveOpen: true)) {
            writer.Write(value: canonical.Length);
            foreach (var material in canonical) { writer.Write(value: material); }
            writer.Write(value: mesh is { Chunks.Count: > 0 });
            writer.Write(value: pieceCount);
            var map = materials.Length == 0 ? null : new SdfMeshMaterials.Remap(materials, canonical);
            for (var piece = 0; piece < pieceCount; piece++) {
                WriteMesh(writer, PieceAt(mesh: mesh!, index: piece), grid, map, exact, allocator, owner);
            }
        }
    }

    // Exact checkpoints carry six float planes. A published vertex has three codes and an octahedral normal.
    // The temporary word plane is reused across attributes and pieces.
    internal static (int Capacity, long Peak) PayloadSize(SdfMesh? mesh, bool exact) {
        var bytes = 4096L;
        var scratch = 0L;
        var pieceCount = PieceCount(mesh: mesh);

        for (var pieceAt = 0; (pieceAt < pieceCount); pieceAt++) {
            var piece = PieceAt(mesh: mesh!, index: pieceAt);
            var width = ((piece.VertexCount <= 65536) ? 2 : 4);

            bytes += 128L + (exact ? 24L : 13L) * piece.VertexCount + (long)width * piece.IndexCount + 4L * piece.TriangleCount;
            bytes += 32L * piece.Members.Length + piece.VertexMembers.Length + 12L * piece.Influences.Length;
            scratch = Math.Max(scratch, 4L * Math.Max(piece.VertexCount, piece.Influences.Length));
            foreach (var level in piece.Levels) { bytes += 16L + (long)width * level.IndexCount + 4L * level.MaterialCount; }
            if (piece.Clusters is { } clusters) { bytes += (24L + 4L * clusters.Levels) * clusters.Count; }
        }
        return ((int)Math.Min(bytes, Array.MaxLength), bytes + scratch);
    }

    // Writes an entry's envelope, header then zlib-compressed payload then the checksum of both, straight to the stream
    // with no entry-sized staging: the checksum is accumulated over the bytes as they pass.
    internal static void EncodePayload(Stream output, UInt128 key, ReadOnlySpan<byte> payload) {
        Span<byte> header = stackalloc byte[HeaderBytes];

        BinaryPrimitives.WriteUInt64LittleEndian(destination: header, value: Magic);
        BinaryPrimitives.WriteUInt128LittleEndian(destination: header[8..], value: key);
        BinaryPrimitives.WriteInt32LittleEndian(destination: header[24..], value: payload.Length);

        var hashed = new HashingStream(output);

        hashed.Write(buffer: header);
        using (var compressor = new ZLibStream(hashed, CompressionLevel.Fastest, leaveOpen: true)) {
            compressor.Write(buffer: payload);
        }
        Span<byte> checksum = stackalloc byte[ChecksumBytes];

        BinaryPrimitives.WriteUInt128LittleEndian(destination: checksum, value: hashed.Hash);
        output.Write(buffer: checksum);
    }

    // Passes bytes to the entry's stream and folds each into a running XxHash128, the checksum the envelope ends in.
    private sealed class HashingStream(Stream inner) : DigestingStream(inner: inner) {
        private readonly XxHash128 m_hash = new();

        public UInt128 Hash => m_hash.GetCurrentHashAsUInt128();

        protected override void Append(ReadOnlySpan<byte> bytes) => m_hash.Append(source: bytes);
    }
    private static void WriteMesh(BinaryWriter writer, SdfMesh mesh, SdfMeshVertexGrid grid, SdfMeshMaterials.Remap? map, bool exact, IAllocator? allocator, IAllocationObserver? owner) {
        WriteVector(writer, mesh.BakeCell);
        using var held = mesh.Hold();

        if (!held.Readable) { throw new InvalidOperationException(message: "A mesh whose store could not restore its planes cannot be encoded."); }

        var positions = held.Positions.Span;
        var width = (exact ? ExactWidth : CodeWidth);

        writer.Write(value: ((byte)width));
        WriteVector(value: grid.Center, writer: writer);
        WriteVector(value: grid.Half, writer: writer);
        {
            using var rented = OwnedBuffer<uint>.OfLength(allocator: allocator, observer: owner, clear: false, length: positions.Length);
            var words = rented.AsSpan(start: 0, length: positions.Length);

            for (var axis = 0; (axis < 3); axis++) {
                for (var index = 0; index < words.Length; index++) {
                    words[index] = (exact ? BitConverter.SingleToUInt32Bits(positions[index][axis]) : grid.Code(value: positions[index][axis], axis: axis));
                }
                WritePlane(width: width, words: words, writer: writer);
            }
        }

        var normals = held.Normals.Span;
        var oct = !exact;

        writer.Write(value: oct);
        {
            using var rented = OwnedBuffer<uint>.OfLength(allocator: allocator, observer: owner, clear: false, length: normals.Length);
            var words = rented.AsSpan(start: 0, length: normals.Length);

            if (oct) {
                for (var index = 0; (index < words.Length); index++) { words[index] = SdfMeshVertexGrid.NormalCode(normal: normals[index]); }
                WritePlane(width: 4, words: words, writer: writer);
            } else {
                for (var axis = 0; (axis < 3); axis++) {
                    for (var index = 0; (index < words.Length); index++) { words[index] = BitConverter.SingleToUInt32Bits(value: normals[index][axis]); }
                    WritePlane(width: 4, words: words, writer: writer);
                }
            }
        }
        WritePlane(writer, held.Indices.Span, ((positions.Length <= 65536) ? 2 : 4));
        WriteMaterials(writer, held.TriangleMaterials.Span, map);
        writer.Write(value: mesh.Members.Length);
        foreach (var member in mesh.Members.Span) {
            writer.Write(value: member.SlotOffset);
            WriteVector(writer, member.Position);
            writer.Write(value: member.Orientation.X); writer.Write(value: member.Orientation.Y); writer.Write(value: member.Orientation.Z); writer.Write(value: member.Orientation.W);
        }
        writer.Write(value: mesh.VertexMembers.Length);
        writer.Write(buffer: mesh.VertexMembers.Span);
        {
            var influences = mesh.Influences.Span;

            using var rented = OwnedBuffer<uint>.OfLength(allocator: allocator, observer: owner, clear: false, length: influences.Length);
            var words = rented.AsSpan(start: 0, length: influences.Length);

            for (var field = 0; (field < 3); field++) {
                for (var index = 0; (index < words.Length); index++) {
                    words[index] = ((field == 0) ? influences[index].Blend : ((field == 1) ? influences[index].GradientXY : influences[index].GradientZ));
                }
                WritePlane(width: 4, words: words, writer: writer);
            }
        }
        writer.Write(value: mesh.Levels.Count);
        for (var level = 1; (level <= mesh.Levels.Count); level++) {
            writer.Write(value: mesh.Levels[(level - 1)].Error);
            WritePlane(writer, held.LevelIndices(level: level).Span, ((positions.Length <= 65536) ? 2 : 4));
            WriteMaterials(writer, held.LevelMaterials(level: level).Span, map);
        }
        // The clusters: their count (zero for a mesh drawn whole), their clustered levels, each one's box, then each
        // clustered level's triangles cluster by cluster.
        var clusters = mesh.Clusters;

        writer.Write(value: (clusters?.Count ?? 0));
        if (clusters is null) { return; }
        writer.Write(value: clusters.Levels);
        for (var cluster = 0; (cluster < clusters.Count); cluster++) {
            WriteVector(writer, clusters.Low(cluster: cluster));
            WriteVector(writer, clusters.High(cluster: cluster));
        }
        for (var level = 0; (level < clusters.Levels); level++) {
            for (var cluster = 0; (cluster < clusters.Count); cluster++) { writer.Write(value: clusters.Triangles(cluster: cluster, level: level)); }
        }
    }
    private static void WriteMaterials(BinaryWriter writer, ReadOnlySpan<uint> materials, SdfMeshMaterials.Remap? map) {
        var width = 1;

        foreach (var material in materials) { if ((map?.Renumber(material) ?? material) > byte.MaxValue) { width = 4; break; } }
        WritePlane(map: map, width: width, words: materials, writer: writer);
    }
    private static void WritePlane(BinaryWriter writer, ReadOnlySpan<uint> words, int width, SdfMeshMaterials.Remap? map = null) {
        writer.Write(value: ((byte)width));
        writer.Write(value: words.Length);
        // Byte planes lie one after another, each the low-first byte of every word's delta; a plane is written in chunks so
        // no plane-sized array stands between the words and the stream.
        Span<byte> chunk = stackalloc byte[4096];

        for (var plane = 0; (plane < width); plane++) {
            var previous = 0U;

            for (var start = 0; (start < words.Length); start += chunk.Length) {
                var count = Math.Min(val1: chunk.Length, val2: (words.Length - start));

                for (var at = 0; (at < count); at++) {
                    var word = (map?.Renumber(words[(start + at)]) ?? words[(start + at)]);

                    chunk[at] = ((byte)(unchecked((word - previous)) >> (plane * 8)));
                    previous = word;
                }
                writer.Write(buffer: chunk[..count]);
            }
        }
    }
    private static void WriteVector(BinaryWriter writer, Vector3 value) { writer.Write(value: value.X); writer.Write(value: value.Y); writer.Write(value: value.Z); }
}
