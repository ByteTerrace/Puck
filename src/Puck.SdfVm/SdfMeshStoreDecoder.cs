using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using static Puck.SdfVm.SdfMeshStoreCodec;

namespace Puck.SdfVm;

// Restores the versioned entry into the storage chosen by its reader.
internal static class SdfMeshStoreDecoder {
    // The most bytes an entry's payload expands to.
    private const int MostPayloadBytes = 1_073_741_824;
    // Why an entry whose payload does not expand to a mesh's planes is refused, and why a decode let go before its end is.
    private const string InvalidPayload = "holds invalid compressed mesh data";
    private const string LetGo = "was let go before its decode ended";

    internal static bool TryPayload(ReadOnlySpan<byte> bytes, UInt128 key, out ReadOnlySpan<byte> compressed,
        out int length, [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? refusal) {
        compressed = default;
        length = 0;
        refusal = "is truncated";
        if (bytes.Length < (HeaderBytes + ChecksumBytes)) { return false; }
        var body = bytes[..(bytes.Length - ChecksumBytes)];

        refusal = "fails its checksum";
        if (XxHash128.HashToUInt128(body) != BinaryPrimitives.ReadUInt128LittleEndian(source: bytes[body.Length..])) { return false; }
        return TryHeader(body: body, compressed: out compressed, key: key, length: out length, refusal: out refusal);
    }
    // The checks an entry's header passes once its checksum holds: the format's tag, the key it was asked by, and a payload
    // length within an array that a compressed stream follows.
    private static bool TryHeader(ReadOnlySpan<byte> body, UInt128 key, out ReadOnlySpan<byte> compressed, out int length,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? refusal) {
        compressed = default;
        length = 0;
        refusal = "is not a mesh entry of this format";
        if (BinaryPrimitives.ReadUInt64LittleEndian(source: body) != Magic) { return false; }
        refusal = "holds another geometry's mesh";
        if (BinaryPrimitives.ReadUInt128LittleEndian(source: body[8..]) != key) { return false; }
        refusal = InvalidPayload;
        length = BinaryPrimitives.ReadInt32LittleEndian(source: body[24..]);
        compressed = body[HeaderBytes..];
        return (length > 0) && (length <= MostPayloadBytes) && !compressed.IsEmpty;
    }
    // The bytes an entry's payload expands to as its header states them, unchecked (its checksum is not read): what a reader
    // reserves for an entry's decode before it has decoded it. Zero for bytes that hold no header of this format.
    internal static int StatedPayloadBytes(ReadOnlySpan<byte> bytes) =>
        (((bytes.Length >= (HeaderBytes + ChecksumBytes)) && (BinaryPrimitives.ReadUInt64LittleEndian(source: bytes) == Magic)) ? Math.Clamp(value: BinaryPrimitives.ReadInt32LittleEndian(source: bytes[24..]), min: 0, max: MostPayloadBytes) : 0);

    // An entry expands to exactly its header's length: a stream that runs short or past it is refused.
    internal static bool TryInflate(ReadOnlySpan<byte> compressed, Span<byte> destination) =>
        ZLibDecoder.TryDecompress(bytesWritten: out var written, destination: destination, source: compressed) && (written == destination.Length);

    // Decodes an entry into a storage, which keeps each plane where the mesh will live: the resumable decode (EntryDecode)
    // run to its end in one call. `taking` is the taking group's material ids: the triangle ids are written renumbered to
    // them when the mesh can be held in them and renumbered back by place (SdfMeshMaterials.Remap), and as the entry stores
    // them otherwise; `materials` answers the ids the written mesh carries, which the storage is told before it is sized
    // (SdfMeshStorage.WritesMaterialsIn). A restore (`restoring`) passes as `taking` the ids the mesh already carries and
    // writes every plane in them, so a plane a published mesh let go comes back as it was first written. `declined` marks
    // an entry that is sound but whose shape the storage did not take.
    internal static bool TryDecode(ReadOnlyMemory<byte> bytes, UInt128 key, SdfMeshStorage storage, int[]? taking, out SdfMesh? mesh,
        out int[] materials, [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? refusal, out bool declined, in SdfMeshStoreWorkspace workspace, MemoryAccount.Owner owner, IAllocator? allocator = null, bool restoring = false) {
        using var decode = new EntryDecode(allocator: allocator, bytes: bytes, key: key, owner: owner, restoring: restoring, storage: storage, taking: taking, workspace: workspace);

        while (!decode.Advance(budget: WorkBudget.Unbounded)) { }
        mesh = decode.Mesh;
        materials = decode.Materials;
        declined = decode.Declined;
        if (decode.Decoded) {
            refusal = null;
            return true;
        }
        refusal = (decode.Refusal ?? LetGo);
        return false;
    }

    /// <summary>
    /// The decode of one store entry into a storage (<see cref="TryDecode"/>) as resumable work
    /// (<see cref="IResumableWork"/>): each <see cref="Advance"/> runs it from where it stood until it ends or its budget is
    /// spent at a resume point, so a large entry's decode spreads over a job's units. Its phases, in order: the checksum,
    /// folded over the entry's bytes a run at a time; the header's checks and the workspace's reservation and sizing; the
    /// payload's inflation, a run of expanded bytes at a time; the palette; the shape, one piece's plane headers a step,
    /// which records where each plane lies; the storage's sizing; the planes, each written in runs of elements; and the
    /// storage's finish. A resume point lies between any two of those steps, and a step reads the budget only after it has
    /// worked, so every call advances.
    /// <para>Its state is its own (a phase, the inflater's stream, the cursors over the pieces, the planes and a plane's
    /// elements with the running values its deltas are predicted from), its partial outputs lie in the workspace it reserved
    /// and in the storage, and nothing of it is a thread's: consecutive calls may run on different threads, and whatever
    /// budgets cut it, it writes the mesh and the material ids one unbounded call writes, bit for bit.</para>
    /// <para>Once it has ended its results are those of the one-shot decode's outputs: <see cref="Decoded"/> its answer,
    /// <see cref="Mesh"/>, <see cref="Materials"/>, <see cref="Refusal"/> and <see cref="Declined"/>; the mesh is the caller's.
    /// A refusal ends it as the one-shot's does (the storage abandoned, the workspace released); an exception the one-shot
    /// lets escape escapes <see cref="Advance"/> after the same release. <see cref="Dispose"/> before its end releases the
    /// workspace and abandons the storage as a failed decode does.</para>
    /// </summary>
    internal sealed class EntryDecode : IResumableWork, IDisposable {
        // How much one step does before the budget is read again: the checksum's bytes, the expanded bytes and a plane's
        // elements, each a small part of a job's unit (JobUnit.Budget) on the machines the engine runs on.
        private const int ChecksumBytesPerStep = (4 << 20);
        private const int InflateBytesPerStep = (128 << 10);
        private const int ElementsPerStep = (32 << 10);

        private readonly ReadOnlyMemory<byte> m_bytes;
        private readonly UInt128 m_key;
        private readonly SdfMeshStorage m_storage;
        private readonly int[]? m_taking;
        private readonly SdfMeshStoreWorkspace m_workspace;
        private readonly MemoryAccount.Owner m_owner;
        private readonly IAllocator? m_allocator;
        private readonly bool m_restoring;
        // The planes in the entry's order, recorded as the shape walk passes them.
        private readonly List<PlaneWork> m_planes = [];

        private Phase m_phase;
        // The checksum folded so far and the bytes it holds.
        private XxHash128? m_hash;
        private int m_hashed;
        // The payload's length, the workspace it expands into, and the inflater's stream with the compressed bytes it has
        // consumed and the bytes it has written.
        private int m_length;
        private OwnedBuffer<byte>? m_decoded;
        private ZLibDecoder? m_inflater;
        private int m_consumed;
        private int m_inflated;
        // The palette, whether the mesh is chunked, the pieces' shapes, and the shape walk's position and piece.
        private int[] m_palette = [];
        private bool m_chunked;
        private SdfMeshPieceShape[] m_pieces = [];
        private int m_position;
        private int m_piece;
        private SdfMeshShape? m_shape;
        private SdfMeshMaterials.Remap? m_remap;
        // Whether the storage holds what its Begin sized and Finish has not handed on, which a failure abandons.
        private bool m_writing;
        // The plane being written, its next element, and the running values its deltas are predicted from.
        private int m_plane;
        private int m_element;
        private uint m_first;
        private uint m_second;
        private uint m_third;

        /// <summary>Initializes a new instance of the <see cref="EntryDecode"/> class; nothing is read until the first
        /// <see cref="Advance"/>.</summary>
        /// <param name="bytes">The entry's bytes, which must stay readable and unchanged until the decode has ended.</param>
        /// <param name="key">The key the entry was asked by.</param>
        /// <param name="storage">The storage the planes are written into.</param>
        /// <param name="taking">The taking group's material ids, or <see langword="null"/>.</param>
        /// <param name="workspace">How the expanded planes' workspace is reserved.</param>
        /// <param name="owner">The read's owner the workspace is reserved under and charged to.</param>
        /// <param name="allocator">The allocator of the workspace, or <see langword="null"/> for the process's.</param>
        /// <param name="restoring">Whether the decode restores a published mesh's planes in the ids it carries.</param>
        public EntryDecode(ReadOnlyMemory<byte> bytes, UInt128 key, SdfMeshStorage storage, int[]? taking, SdfMeshStoreWorkspace workspace, MemoryAccount.Owner owner, IAllocator? allocator = null, bool restoring = false) {
            m_bytes = bytes;
            m_key = key;
            m_storage = storage;
            m_taking = taking;
            m_workspace = workspace;
            m_owner = owner;
            m_allocator = allocator;
            m_restoring = restoring;
        }

        /// <summary>Gets whether the decode has ended, decoded, refused or let go.</summary>
        public bool Ended => (m_phase == Phase.Ended);
        /// <summary>Gets whether the decode ended with the entry's mesh written: the one-shot decode's answer.</summary>
        public bool Decoded { get; private set; }
        /// <summary>Gets the mesh written, or <see langword="null"/> for a sound entry whose bake found no surface, a storage
        /// that takes parts of a mesh that exists already, or a decode that did not end decoded.</summary>
        public SdfMesh? Mesh { get; private set; }
        /// <summary>Gets the material ids the written mesh carries; none until it has ended decoded.</summary>
        public int[] Materials { get; private set; } = [];
        /// <summary>Gets why the entry was refused once the decode has ended without it, or <see langword="null"/>.</summary>
        public string? Refusal { get; private set; }
        /// <summary>Gets whether the entry is sound but the storage, or the workspace's account, did not take it.</summary>
        public bool Declined { get; private set; }
        // Includes refusals after decode scratch was admitted. An incompatible storage shape
        // is a permanent refusal and leaves this empty.
        internal SdfMeshReadShortfall Shortfall { get; private set; }

        /// <inheritdoc/>
        public bool Advance(WorkBudget budget) {
            if (m_phase == Phase.Ended) { return true; }
            try {
                while (!Step()) {
                    if (budget.Spent) { return false; }
                }
                return true;
            } catch (HostMemoryRefusedException exception) {
                return WaitForMemory(exception.Message);
            } catch (Exception exception) when ((exception is IOException or InvalidDataException or ArgumentException or OverflowException)) {
                return Refuse(refusal: $"is no mesh: {exception.Message}");
            } catch {
                Release();
                throw;
            }
        }
        /// <summary>Releases the workspace; a decode that has not ended abandons what its storage holds and ends refused.</summary>
        public void Dispose() {
            if (m_phase == Phase.Ended) { return; }
            Refusal = LetGo;
            Release();
        }

        // Runs one step of the decode; true once it has ended.
        private bool Step() => m_phase switch {
            Phase.Checksum => Checksum(),
            Phase.Inflate => Inflate(),
            Phase.Palette => Palette(),
            Phase.Shape => Shape(),
            Phase.Begin => Begin(),
            Phase.Planes => Planes(),
            _ => Finish(),
        };
        // Folds the next run of the entry's bytes into its checksum. Once all are in it checks the header, then reserves the
        // expanded planes before they are allocated, beside the entry's bytes and under the read's one owner, so a read
        // admitted alone is admitted whole: a decode that finds no room in its patience declines the entry, which stays in
        // the store, and its caller misses, so the mesh is derived or read again. The expanded entry belongs to this decode
        // alone: a shared pool would retain a large buffer per size bucket on every worker after a parallel store load, even
        // though no mesh borrows the encoded planes.
        private bool Checksum() {
            var bytes = m_bytes.Span;

            if (m_hash is null) {
                if (bytes.Length < (HeaderBytes + ChecksumBytes)) { return Refuse(refusal: "is truncated"); }
                m_hash = new XxHash128();
            }

            var body = bytes[..(bytes.Length - ChecksumBytes)];
            var end = Math.Min(val1: (m_hashed + ChecksumBytesPerStep), val2: body.Length);

            m_hash.Append(source: body[m_hashed..end]);
            m_hashed = end;
            if (m_hashed < body.Length) { return false; }
            if (m_hash.GetCurrentHashAsUInt128() != BinaryPrimitives.ReadUInt128LittleEndian(source: bytes[body.Length..])) { return Refuse(refusal: "fails its checksum"); }
            if (!TryHeader(body: body, compressed: out _, key: m_key, length: out m_length, refusal: out var refusal)) { return Refuse(refusal: refusal); }
            m_decoded = new OwnedBuffer<byte>(allocator: m_allocator, observer: m_owner);
            if (!m_workspace.TryReserve(bytes: (((long)bytes.Length) + m_length), owner: m_owner)) { return WaitForMemory(SdfMeshStore.WorkspaceRefusal); }
            m_decoded.Resize(clear: false, length: m_length, preserve: false);
            m_inflater = new ZLibDecoder();
            m_phase = Phase.Inflate;
            return false;
        }
        // Expands the next run of the payload. An entry expands to exactly its header's length from exactly its compressed
        // bytes, as the one-shot inflate answers (TryInflate): a stream that runs short of it or past it, or leaves bytes
        // behind it, is refused. The last run's window reaches the payload's end, as the one-shot's does.
        private bool Inflate() {
            var bytes = m_bytes.Span;
            var compressed = bytes[HeaderBytes..(bytes.Length - ChecksumBytes)];
            var destination = m_decoded!.GetSpan();
            var end = Math.Min(val1: (m_inflated + InflateBytesPerStep), val2: destination.Length);
            var status = m_inflater!.Decompress(bytesConsumed: out var consumed, bytesWritten: out var written, destination: destination[m_inflated..end], source: compressed[m_consumed..]);

            m_consumed += consumed;
            m_inflated += written;
            if ((status == OperationStatus.DestinationTooSmall) && (m_inflated < destination.Length) && ((consumed + written) > 0)) { return false; }
            if ((status != OperationStatus.Done) || (m_inflated != destination.Length) || (m_consumed != compressed.Length)) { return Refuse(refusal: InvalidPayload); }
            m_inflater.Dispose();
            m_inflater = null;
            m_phase = Phase.Palette;
            return false;
        }
        // Reads the palette, whether the mesh is chunked, and how many pieces it holds.
        private bool Palette() {
            var cursor = new Cursor(data: m_decoded!.GetSpan());
            var palette = new int[cursor.Count(itemBytes: 4)];

            for (var index = 0; (index < palette.Length); index++) { palette[index] = cursor.ReadInt32(); }

            var chunked = cursor.ReadBoolean();
            var pieces = new SdfMeshPieceShape[cursor.Count(itemBytes: 32)];

            if ((chunked && (pieces.Length == 0)) || (!chunked && (pieces.Length > 1)) || ((pieces.Length == 0) && (palette.Length != 0))) { return Refuse(refusal: InvalidPayload); }
            m_palette = palette;
            m_chunked = chunked;
            m_pieces = pieces;
            m_position = cursor.Position;
            m_phase = Phase.Shape;
            return false;
        }
        // The first walk, a piece a step: reads each plane's header and skips its bytes, which gives the shape before any
        // plane is decoded, and records where each plane lies for the walk that decodes them (Planes).
        private bool Shape() {
            if (m_piece < m_pieces.Length) {
                var cursor = new Cursor(data: m_decoded!.GetSpan()) { Position = m_position };

                m_pieces[m_piece] = Walk(cursor: ref cursor, piece: m_piece, planes: m_planes);
                m_position = cursor.Position;
                m_piece++;
                return false;
            }
            if (m_position != m_decoded!.Length) { return Refuse(refusal: InvalidPayload); }
            m_shape = Shaped(chunked: m_chunked, pieces: m_pieces);
            m_remap = SdfMeshMaterials.RemapOf(from: m_palette, restoring: m_restoring, to: m_taking);
            m_phase = Phase.Begin;
            return false;
        }
        // Tells the storage the ids the mesh is written in and sizes it; from here a failure abandons what it sized.
        private bool Begin() {
            m_writing = true;
            m_storage.WritesMaterialsIn(materials: ((m_remap is null) ? m_palette : m_taking!));
            if (!m_storage.Begin(shape: m_shape!)) { return Refuse(declined: true, refusal: "holds a mesh whose parts no longer fit the storage that restores them"); }
            m_plane = 0;
            m_element = 0;
            m_first = 0U;
            m_second = 0U;
            m_third = 0U;
            m_phase = Phase.Planes;
            return false;
        }
        // The second walk: writes the next run of the current plane into the span the storage hands out for it, or skips a
        // plane it does not take. Once every plane is written, a mesh whose ids collided is written again in the entry's own.
        private bool Planes() {
            if (m_plane < m_planes.Count) {
                if (Write(plane: m_planes[m_plane])) {
                    m_plane++;
                    m_element = 0;
                    m_first = 0U;
                    m_second = 0U;
                    m_third = 0U;
                }
                return false;
            }
            // An id outside the palette that the taking group names: the mesh is held in the entry's ids, and the group
            // renumbers it by place. A restore writes the ids the mesh carries, whatever they collide with.
            if (m_restoring || (m_remap is not { Collided: true })) {
                m_phase = Phase.Finish;
                return false;
            }
            m_storage.Abandon();
            m_remap = null;
            m_phase = Phase.Begin;
            return false;
        }
        // Builds the mesh over the written planes.
        private bool Finish() {
            var mesh = m_storage.Finish();

            m_writing = false;
            Mesh = mesh;
            Materials = ((m_remap is null) ? m_palette : m_taking!);
            Decoded = true;
            Refusal = null;
            Release();
            return true;
        }
        private bool WaitForMemory(string refusal) {
            Shortfall = new((long)m_bytes.Length + m_length, m_shape?.PlaneBytes ?? 0L);
            return Refuse(declined: true, refusal: refusal);
        }
        // Ends the decode refused: nothing is handed on, and what it holds is released.
        private bool Refuse(string refusal, bool declined = false) {
            Refusal = refusal;
            Declined = declined;
            Decoded = false;
            Mesh = null;
            Materials = [];
            Release();
            return true;
        }
        // Abandons what the storage holds unless Finish handed it on, then frees the workspace.
        private void Release() {
            m_phase = Phase.Ended;
            if (m_writing) {
                m_writing = false;
                m_storage.Abandon();
            }
            m_inflater?.Dispose();
            m_inflater = null;
            m_decoded?.Dispose();
            m_decoded = null;
        }
        // Writes the next run of one plane, from its next element: true once the plane is written or skipped. A plane's
        // length is checked against its span at its first run.
        private bool Write(PlaneWork plane) {
            ReadOnlySpan<byte> data = m_decoded!.GetSpan();

            switch (plane.Kind) {
                case PlaneKind.Positions: {
                    if (!m_storage.Positions(destination: out var positions, piece: plane.Piece)) { return true; }
                    if (m_element == 0) { RequireLength(actual: positions.Length, expected: plane.X.Count); }

                    var end = Next(length: positions.Length);

                    DecodePositions(destination: positions, end: end, grid: plane.Grid, start: m_element, width: plane.Width, x: plane.X.In(data: data), y: plane.Y.In(data: data), z: plane.Z.In(data: data), px: ref m_first, py: ref m_second, pz: ref m_third);
                    return Moved(end: end, length: positions.Length);
                }
                case PlaneKind.Octahedral: {
                    if (!m_storage.Normals(destination: out var octahedral, piece: plane.Piece)) { return true; }
                    if (m_element == 0) { RequireLength(actual: octahedral.Length, expected: plane.X.Count); }

                    var end = Next(length: octahedral.Length);

                    DecodeOctahedral(destination: octahedral, end: end, plane: plane.X.In(data: data), previous: ref m_first, start: m_element);
                    return Moved(end: end, length: octahedral.Length);
                }
                case PlaneKind.Normals: {
                    if (!m_storage.Normals(destination: out var components, piece: plane.Piece)) { return true; }
                    if (m_element == 0) { RequireLength(actual: components.Length, expected: plane.X.Count); }

                    var end = Next(length: components.Length);

                    DecodePositions(destination: components, end: end, grid: plane.Grid, start: m_element, width: ExactWidth, x: plane.X.In(data: data), y: plane.Y.In(data: data), z: plane.Z.In(data: data), px: ref m_first, py: ref m_second, pz: ref m_third);
                    return Moved(end: end, length: components.Length);
                }
                case PlaneKind.Indices: {
                    if (!m_storage.Indices(destination: out var indexWords, piece: plane.Piece)) { return true; }
                    return WriteWords(destination: indexWords, plane: plane, data: data, remap: null);
                }
                case PlaneKind.Materials: {
                    if (!m_storage.Materials(destination: out var materialWords, piece: plane.Piece)) { return true; }
                    return WriteWords(destination: materialWords, plane: plane, data: data, remap: m_remap);
                }
                case PlaneKind.Members: {
                    if (!m_storage.Members(destination: out var memberWords, piece: plane.Piece)) { return true; }
                    if (m_element == 0) { RequireLength(actual: memberWords.Length, expected: plane.X.Count); }

                    var end = Next(length: memberWords.Length);

                    DecodeMembers(bytes: data.Slice(length: (plane.X.Count * 32), start: plane.X.Start), destination: memberWords, end: end, start: m_element);
                    return Moved(end: end, length: memberWords.Length);
                }
                case PlaneKind.VertexMembers: {
                    if (!m_storage.VertexMembers(destination: out var vertexMemberBytes, piece: plane.Piece)) { return true; }
                    data.Slice(length: plane.X.Count, start: plane.X.Start).CopyTo(destination: vertexMemberBytes);
                    return true;
                }
                case PlaneKind.Influences: {
                    if (!m_storage.Influences(destination: out var influences, piece: plane.Piece)) { return true; }
                    if (m_element == 0) { RequireLength(actual: influences.Length, expected: plane.X.Count); }

                    var end = Next(length: influences.Length);

                    DecodeInfluences(blend: ref m_first, blends: plane.X.In(data: data), destination: influences, end: end, gradientXY: plane.Y.In(data: data), gradientZ: plane.Z.In(data: data), start: m_element, xy: ref m_second, z: ref m_third);
                    return Moved(end: end, length: influences.Length);
                }
                case PlaneKind.LevelIndices: {
                    if (!m_storage.LevelIndices(destination: out var levelIndexWords, level: plane.Level, piece: plane.Piece)) { return true; }
                    return WriteWords(destination: levelIndexWords, plane: plane, data: data, remap: null);
                }
                default: {
                    if (!m_storage.LevelMaterials(destination: out var levelMaterialWords, level: plane.Level, piece: plane.Piece)) { return true; }
                    return WriteWords(destination: levelMaterialWords, plane: plane, data: data, remap: m_remap);
                }
            }
        }
        // Writes the next run of a word plane, renumbering a material plane's run as it lands.
        private bool WriteWords(Span<uint> destination, PlaneWork plane, ReadOnlySpan<byte> data, SdfMeshMaterials.Remap? remap) {
            if (m_element == 0) { RequireLength(actual: destination.Length, expected: plane.X.Count); }

            var end = Next(length: destination.Length);

            DecodePlane(destination: destination, end: end, plane: plane.X.In(data: data), previous: ref m_first, start: m_element);
            remap?.Apply(ids: destination[m_element..end]);
            return Moved(end: end, length: destination.Length);
        }
        // The end of the run a plane's next step writes.
        private int Next(int length) => Math.Min(val1: (m_element + ElementsPerStep), val2: length);
        // Moves the plane's cursor past a written run; true once the plane is written.
        private bool Moved(int end, int length) {
            m_element = end;
            return (end == length);
        }

        private enum Phase { Checksum, Inflate, Palette, Shape, Begin, Planes, Finish, Ended }
    }

    // Validates the planes' counts against each other before a storage sizes its parts by them.
    private static SdfMeshShape Shaped(bool chunked, SdfMeshPieceShape[] pieces) {
        foreach (var piece in pieces) {
            if (((piece.Indices % 3) != 0) || ((piece.Materials != 0) && (piece.Materials != piece.Triangles)) || ((piece.Normals != 0) && (piece.Normals != piece.Vertices))) {
                throw new InvalidDataException(message: "Invalid attribute counts.");
            }
            // A chunk is a view of the joined attributes: every chunk carries the attributes the first does, and no skin.
            if (chunked && (((piece.Normals != 0) != (pieces[0].Normals != 0)) || ((piece.Materials != 0) != (pieces[0].Materials != 0)) || (piece.Members != 0) || (piece.VertexMembers != 0) || (piece.Influences != 0))) {
                throw new InvalidDataException(message: "Invalid chunk attributes.");
            }
        }

        return new SdfMeshShape(Chunked: chunked, Encloses: true, Pieces: pieces);
    }
    // Reads one piece's plane headers in the entry's order, skipping each plane's bytes, and returns the piece's shape; each
    // plane it passes is recorded in that order, with where its bytes lie, for the walk that decodes them (EntryDecode).
    private static SdfMeshPieceShape Walk(ref Cursor cursor, int piece, List<PlaneWork> planes) {
        var cell = cursor.ReadVector();

        if (!float.IsFinite(f: cell.LengthSquared()) || (Vector3.Min(value1: cell, value2: Vector3.Zero) != Vector3.Zero)) { throw new InvalidDataException(message: "Invalid contour cell."); }
        var width = cursor.ReadByte();

        if (width is not (CodeWidth or ExactWidth)) { throw new InvalidDataException(message: "Invalid position width."); }
        var center = cursor.ReadVector();
        var half = cursor.ReadVector();

        if (!SdfMeshVertexGrid.TryOf(center: center, grid: out var grid, half: half)) { throw new InvalidDataException(message: "Invalid vertex grid."); }
        var x = ReadPlaneBytes(cursor: ref cursor);
        var y = ReadPlaneBytes(cursor: ref cursor);
        var z = ReadPlaneBytes(cursor: ref cursor);

        RequireVectorPlanes(width: width, x: x, y: y, z: z);
        var vertices = x.Count;

        planes.Add(item: new PlaneWork(Grid: grid, Kind: PlaneKind.Positions, Piece: piece, Width: width, X: x, Y: y, Z: z));
        var normals = 0;

        if (cursor.ReadBoolean()) {
            var words = ReadPlaneBytes(cursor: ref cursor);

            if (words.Width != 4) { throw new InvalidDataException(message: "Invalid octahedral width."); }
            normals = words.Count;
            planes.Add(item: new PlaneWork(Kind: PlaneKind.Octahedral, Piece: piece, X: words));
        } else {
            x = ReadPlaneBytes(cursor: ref cursor);
            y = ReadPlaneBytes(cursor: ref cursor);
            z = ReadPlaneBytes(cursor: ref cursor);
            RequireVectorPlanes(width: 4, x: x, y: y, z: z);
            normals = x.Count;
            planes.Add(item: new PlaneWork(Grid: grid, Kind: PlaneKind.Normals, Piece: piece, X: x, Y: y, Z: z));
        }
        var indices = ReadPlaneBytes(cursor: ref cursor);

        planes.Add(item: new PlaneWork(Kind: PlaneKind.Indices, Piece: piece, X: indices));
        var materials = ReadPlaneBytes(cursor: ref cursor);

        planes.Add(item: new PlaneWork(Kind: PlaneKind.Materials, Piece: piece, X: materials));
        var members = cursor.Count(itemBytes: 32);
        var memberStart = cursor.Position;

        _ = cursor.Take(length: (members * 32));
        planes.Add(item: new PlaneWork(Kind: PlaneKind.Members, Piece: piece, X: new PlaneAt(Count: members, Start: memberStart, Width: 32)));
        var vertexMembers = cursor.Count(itemBytes: 1);
        var vertexMemberStart = cursor.Position;

        _ = cursor.Take(length: vertexMembers);
        planes.Add(item: new PlaneWork(Kind: PlaneKind.VertexMembers, Piece: piece, X: new PlaneAt(Count: vertexMembers, Start: vertexMemberStart, Width: 1)));
        var blends = ReadPlaneBytes(cursor: ref cursor);
        var xy = ReadPlaneBytes(cursor: ref cursor);
        var gradientZ = ReadPlaneBytes(cursor: ref cursor);

        if ((blends.Count != xy.Count) || (blends.Count != gradientZ.Count)) { throw new InvalidDataException(message: "Invalid influence planes."); }
        planes.Add(item: new PlaneWork(Kind: PlaneKind.Influences, Piece: piece, X: blends, Y: xy, Z: gradientZ));
        var levels = new SdfMeshLevelShape[cursor.Count(itemBytes: 14)];

        for (var level = 0; (level < levels.Length); level++) {
            var error = cursor.ReadSingle();
            var levelIndices = ReadPlaneBytes(cursor: ref cursor);

            planes.Add(item: new PlaneWork(Kind: PlaneKind.LevelIndices, Level: level, Piece: piece, X: levelIndices));
            var levelMaterials = ReadPlaneBytes(cursor: ref cursor);

            planes.Add(item: new PlaneWork(Kind: PlaneKind.LevelMaterials, Level: level, Piece: piece, X: levelMaterials));
            levels[level] = new SdfMeshLevelShape(Error: error, Indices: levelIndices.Count, Materials: levelMaterials.Count);
        }

        return new SdfMeshPieceShape(BakeCell: cell, Clusters: ReadClusters(cursor: ref cursor, levels: levels, triangles: (indices.Count / 3)), Grid: grid, Indices: indices.Count, Influences: blends.Count, Levels: levels, Materials: materials.Count, Members: members, Normals: normals, VertexMembers: vertexMembers, Vertices: vertices);
    }
    // A piece's clusters, after its levels (SdfMeshStoreCodec.WriteMesh): none for a count of zero; each clustered level's
    // runs must cover that level's triangles exactly.
    private static SdfMeshClusters? ReadClusters(ref Cursor cursor, SdfMeshLevelShape[] levels, int triangles) {
        var count = cursor.Count(itemBytes: 24);

        if (count == 0) { return null; }
        var clustered = cursor.ReadInt32();

        if ((count < 2) || (count > SdfMeshClusters.MostClusters) || (clustered < 1) || (clustered > Math.Min(val1: SdfMeshClusters.MostLevels, val2: (levels.Length + 1)))) {
            throw new InvalidDataException(message: "Invalid clusters.");
        }
        var low = new Vector3[count];
        var high = new Vector3[count];

        for (var cluster = 0; (cluster < count); cluster++) {
            low[cluster] = cursor.ReadVector();
            high[cluster] = cursor.ReadVector();
        }
        var runs = new int[(count * clustered)];

        for (var level = 0; (level < clustered); level++) {
            var sum = 0L;

            for (var cluster = 0; (cluster < count); cluster++) {
                var run = cursor.ReadInt32();

                if (run < 0) { throw new InvalidDataException(message: "Invalid cluster run."); }
                runs[((level * count) + cluster)] = run;
                sum += run;
            }
            if (sum != ((level == 0) ? triangles : (levels[(level - 1)].Indices / 3))) { throw new InvalidDataException(message: "Cluster runs disagree with their level."); }
        }
        return new SdfMeshClusters(high: high, low: low, triangles: runs);
    }
    private static void RequireVectorPlanes(int width, PlaneAt x, PlaneAt y, PlaneAt z) {
        if ((x.Count != y.Count) || (x.Count != z.Count) || (x.Width != width) || (y.Width != width) || (z.Width != width)) { throw new InvalidDataException(message: "Invalid vector planes."); }
    }
    private static void RequireLength(int expected, int actual) {
        if (expected != actual) { throw new InvalidDataException(message: "A plane disagrees with the shape its storage was sized by."); }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    // A run of positions from their planes, from the running codes of the element before it: a published entry's codes on
    // its grid (SdfMeshVertexGrid.Decode, the decode its native copy was conformed with), or a checkpoint's exact float bits.
    private static void DecodePositions(Span<Vector3> destination, int start, int end, int width, SdfMeshVertexGrid grid, Plane x, Plane y, Plane z, ref uint px, ref uint py, ref uint pz) {
        uint ax = px, ay = py, az = pz;

        if (width == ExactWidth) {
            for (var index = start; (index < end); index++) {
                ax = Add4(bytes: x.Bytes, count: x.Count, index: index, previous: ax);
                ay = Add4(bytes: y.Bytes, count: y.Count, index: index, previous: ay);
                az = Add4(bytes: z.Bytes, count: z.Count, index: index, previous: az);
                destination[index] = new Vector3(x: BitConverter.UInt32BitsToSingle(value: ax), y: BitConverter.UInt32BitsToSingle(value: ay), z: BitConverter.UInt32BitsToSingle(value: az));
            }
        } else {
            for (var index = start; (index < end); index++) {
                ax = Add3(bytes: x.Bytes, count: x.Count, index: index, previous: ax);
                ay = Add3(bytes: y.Bytes, count: y.Count, index: index, previous: ay);
                az = Add3(bytes: z.Bytes, count: z.Count, index: index, previous: az);
                destination[index] = grid.Decode(x: ax, y: ay, z: az);
            }
        }
        px = ax;
        py = ay;
        pz = az;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private static void DecodeOctahedral(Span<Vector3> destination, int start, int end, Plane plane, ref uint previous) {
        var word = previous;

        for (var index = start; (index < end); index++) {
            word = Add4(bytes: plane.Bytes, count: plane.Count, index: index, previous: word);
            destination[index] = SdfMeshVertexGrid.DecodeNormal(word: word);
        }
        previous = word;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private static void DecodePlane(Span<uint> destination, int start, int end, Plane plane, ref uint previous) {
        var count = plane.Count;
        var bytes = plane.Bytes;
        var word = previous;

        switch (plane.Width) {
            case 1:
                for (var index = start; (index < end); index++) { destination[index] = word = unchecked((word + bytes[index])) & 255; }
                break;
            case 2:
                var second = bytes[count..];
                for (var index = start; (index < end); index++) { destination[index] = word = unchecked(((word + bytes[index]) + (((uint)second[index]) << 8))) & 65535; }
                break;
            case 3:
                second = bytes[count..];
                var third = bytes[(2 * count)..];
                for (var index = start; (index < end); index++) { destination[index] = word = unchecked((((word + bytes[index]) + (((uint)second[index]) << 8)) + (((uint)third[index]) << 16))) & 16777215; }
                break;
            default:
                second = bytes[count..];
                third = bytes[(2 * count)..];
                var fourth = bytes[(3 * count)..];
                for (var index = start; (index < end); index++) { destination[index] = word = unchecked(((((word + bytes[index]) + (((uint)second[index]) << 8)) + (((uint)third[index]) << 16)) + (((uint)fourth[index]) << 24))); }
                break;
        }
        previous = word;
    }
    private static void DecodeMembers(ReadOnlySpan<byte> bytes, Span<SdfMeshMember> destination, int start, int end) {
        for (var index = start; (index < end); index++) {
            var member = bytes.Slice(length: 32, start: (index * 32));

            destination[index] = new SdfMeshMember(
                BinaryPrimitives.ReadInt32LittleEndian(source: member),
                new Vector3(x: ReadSingle(at: 4, bytes: member), y: ReadSingle(at: 8, bytes: member), z: ReadSingle(at: 12, bytes: member)),
                new Quaternion(x: ReadSingle(at: 16, bytes: member), y: ReadSingle(at: 20, bytes: member), z: ReadSingle(at: 24, bytes: member), w: ReadSingle(at: 28, bytes: member)));
        }
    }
    private static float ReadSingle(ReadOnlySpan<byte> bytes, int at) => BitConverter.Int32BitsToSingle(value: BinaryPrimitives.ReadInt32LittleEndian(source: bytes[at..]));
    // The three planes of an influence are walked beside one another, a word of each at a time; skinned bodies are the only
    // meshes that carry them.
    private static void DecodeInfluences(Plane blends, Plane gradientXY, Plane gradientZ, Span<SdfMeshInfluence> destination, int start, int end, ref uint blend, ref uint xy, ref uint z) {
        uint b = blend, g = xy, h = z;

        for (var index = start; (index < end); index++) {
            b = Add(index: index, plane: blends, previous: b);
            g = Add(index: index, plane: gradientXY, previous: g);
            h = Add(index: index, plane: gradientZ, previous: h);
            destination[index] = new SdfMeshInfluence(blend: b, gradientXY: g, gradientZ: h);
        }
        blend = b;
        xy = g;
        z = h;
    }
    private static uint Add(Plane plane, int index, uint previous) => plane.Width switch {
        1 => (unchecked((previous + plane.Bytes[index])) & 255),
        2 => Add2(bytes: plane.Bytes, count: plane.Count, index: index, previous: previous),
        3 => Add3(bytes: plane.Bytes, count: plane.Count, index: index, previous: previous),
        _ => Add4(bytes: plane.Bytes, count: plane.Count, index: index, previous: previous),
    };

    // A read position over an entry's inflated bytes. A read past the end is an invalid entry.
    private ref struct Cursor(ReadOnlySpan<byte> data) {
        private readonly ReadOnlySpan<byte> m_data = data;

        public int Position;

        public readonly int Length => m_data.Length;

        public byte ReadByte() {
            Require(bytes: 1);

            return m_data[Position++];
        }
        public bool ReadBoolean() => (ReadByte() != 0);
        public int ReadInt32() {
            Require(bytes: 4);

            var value = BinaryPrimitives.ReadInt32LittleEndian(source: m_data[Position..]);

            Position += 4;

            return value;
        }
        public float ReadSingle() => BitConverter.Int32BitsToSingle(value: ReadInt32());
        public Vector3 ReadVector() {
            var x = ReadSingle();
            var y = ReadSingle();

            return new Vector3(x: x, y: y, z: ReadSingle());
        }
        public ReadOnlySpan<byte> Take(int length) {
            Require(bytes: length);

            var bytes = m_data.Slice(length: length, start: Position);

            Position += length;

            return bytes;
        }
        public int Count(int itemBytes) {
            var count = ReadInt32();

            if ((count < 0) || (count > ((m_data.Length - Position) / itemBytes))) { throw new InvalidDataException(message: "Invalid attribute count."); }

            return count;
        }

        private readonly void Require(int bytes) {
            if ((bytes < 0) || (bytes > (m_data.Length - Position))) { throw new InvalidDataException(message: "The entry ends inside a plane."); }
        }
    }
    private readonly ref struct Plane(ReadOnlySpan<byte> bytes, int count, int width) {
        public ReadOnlySpan<byte> Bytes { get; } = bytes;
        public int Count { get; } = count;
        public int Width { get; } = width;
    }
    // Where a plane lies in an entry's inflated bytes: its first byte, its element count and each element's bytes.
    private readonly record struct PlaneAt(int Start, int Count, int Width) {
        public Plane In(ReadOnlySpan<byte> data) => new(bytes: data.Slice(length: (Count * Width), start: Start), count: Count, width: Width);
    }
    // The planes a decode writes, by what each holds.
    private enum PlaneKind : byte { Positions, Octahedral, Normals, Indices, Materials, Members, VertexMembers, Influences, LevelIndices, LevelMaterials }
    // One plane of a piece, or of one of its coarser levels, as the shape walk found it: a vector plane's three planes (a
    // position's, an exact normal's, an influence's) or one, with its positions' width and grid.
    private readonly record struct PlaneWork(PlaneKind Kind, int Piece, PlaneAt X, PlaneAt Y = default, PlaneAt Z = default, int Level = 0, int Width = 0, SdfMeshVertexGrid Grid = default);

    private static PlaneAt ReadPlaneBytes(ref Cursor cursor) {
        var width = cursor.ReadByte();

        if (width is < 1 or > 4) { throw new InvalidDataException(message: "Invalid attribute width."); }
        var count = cursor.Count(itemBytes: width);
        var start = cursor.Position;

        _ = cursor.Take(length: checked((count * width)));
        return new PlaneAt(Count: count, Start: start, Width: width);
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static uint Add2(ReadOnlySpan<byte> bytes, int count, int index, uint previous) => unchecked(((previous + bytes[index]) + (((uint)bytes[(count + index)]) << 8))) & 65535;
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static uint Add3(ReadOnlySpan<byte> bytes, int count, int index, uint previous) => unchecked((((previous + bytes[index]) + (((uint)bytes[(count + index)]) << 8)) + (((uint)bytes[((2 * count) + index)]) << 16))) & 16777215;
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static uint Add4(ReadOnlySpan<byte> bytes, int count, int index, uint previous) => unchecked(((((previous + bytes[index]) + (((uint)bytes[(count + index)]) << 8)) + (((uint)bytes[((2 * count) + index)]) << 16)) + (((uint)bytes[((3 * count) + index)]) << 24)));
}
