using Puck.Abstractions.Jobs;
using System.Numerics;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

/// <summary>Merges a static contour's planar regions, then partitions it along existing edges before collapse. Every piece's
/// open edges stay fixed through collapse, including every collinear seam vertex, so independently chosen levels
/// meet edge for edge. No new surface or clipping plane is introduced.</summary>
public static class SdfMeshChunks {
    /// <summary>The side of a spatial bin in metres. Triangles belong to their centroid's bin; its box includes their
    /// complete extent, so bin boundaries never clip a triangle.</summary>
    public const float Side = 8f;
    /// <summary>The contour triangles past which one static shape's mesh is chunked as a union's is, so its collapse
    /// runs in pieces at once rather than on one worker for seconds. Below it a chunk's locked seams would only
    /// add triangles to its coarser levels (a terrain sector's first level tripled).</summary>
    public const int WholeTriangles = 131_072;
    /// <summary>The most chunks one mesh is cut into: a mesh that would fill more bins of <see cref="Side"/> takes bins of
    /// twice the side, until it fills no more.</summary>
    public const int MostChunks = 64;

    /// <summary>Merges a static group's planar regions before introducing spatial seams, then levels its pieces at once
    /// when it spans more than one chunk.</summary>
    /// <param name="mesh">The contour, with its actual bake cell.</param>
    /// <param name="preserveFeatures">Whether coarser levels limit crease and material-edge error to the largest bake-cell dimension divided by 8.</param>
    /// <param name="owner">The workspace owner charged for the merge's, the binning's and each collapse's tables, or <see langword="null"/> for none.</param>
    /// <returns>The merged mesh, holding independently levelled chunks when larger than one chunk.</returns>
    /// <param name="allocator">The native allocator the merge's, the binning's and each collapse's lists come from, so a background bake's scratch never reaches the collector, or <see langword="null"/> to rent them.</param>
    public static SdfMesh Bake(SdfMesh mesh, bool preserveFeatures = false, IAllocationObserver? owner = null, IAllocator? allocator = null) {
        var pieces = Split(allocator: allocator, mesh: mesh, owner: owner);

        PoolFork.Run(partitions: pieces.Count, body: part => pieces.Level(allocator: allocator, owner: owner, part: part, preserveFeatures: preserveFeatures));

        return pieces.Join();
    }

    /// <summary>Merges a static group's planar regions and cuts the merged surface into the pieces <see cref="Bake"/>
    /// levels, without levelling any: a caller levels each piece (<see cref="Pieces.Level"/>), on whatever thread, then
    /// joins them (<see cref="Pieces.Join"/>), and the joined mesh is <see cref="Bake"/>'s, whichever order the pieces
    /// were levelled in.</summary>
    /// <param name="mesh">The contour, with its actual bake cell.</param>
    /// <param name="owner">The workspace owner charged for the merge's and the binning's tables, or <see langword="null"/>
    /// for none.</param>
    /// <param name="allocator">The native allocator the merge's and the binning's lists come from, or
    /// <see langword="null"/> to rent them.</param>
    /// <returns>The pieces: one, the whole merged surface, for a mesh no larger than one chunk, empty, or filling one bin;
    /// else one a filled bin, in the order the bins were met.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static Pieces Split(SdfMesh mesh, IAllocationObserver? owner = null, IAllocator? allocator = null) {
        ArgumentNullException.ThrowIfNull(mesh);
        // A split introduces open edges that must remain fixed for independent levels. Merge the original planar
        // surface first, so a flat face does not retain an artificial row of contour vertices at every spatial seam.
        mesh = SdfMeshPlanarMerge.Merge(allocator: allocator, mesh: mesh, owner: owner);
        if (mesh.TriangleCount == 0) { return new Pieces(whole: mesh); }
        using var held = mesh.Hold();
        var positions = held.Positions.Span;
        var low = mesh.PositionLow;
        var size = (mesh.PositionHigh - low);

        if (MathF.Max(x: size.X, y: MathF.Max(x: size.Y, y: size.Z)) <= Side) { return new Pieces(whole: mesh); }

        using var scope = new RentedScope(allocator: allocator, owner: owner);
        var triangleCount = mesh.TriangleCount;
        var bins = scope.LongMap<int>(capacity: MostChunks);
        var binOf = scope.Buffer<int>(length: triangleCount);
        var indices = held.Indices.Span;
        var normals = held.Normals.Span;
        var materials = held.TriangleMaterials.Span;

        static long BinKey(int x, int y, int z) {
            const int Bias = (1 << 20);
            const long Mask = 0x1F_FFFFL;

            return (((((long)(x + Bias)) & Mask) << 42) | ((((long)(y + Bias)) & Mask) << 21) | (((long)(z + Bias)) & Mask));
        }

        // A mesh spread wider than MostChunks bins (the world group's far ground) takes bins of twice the side until it
        // fills no more: at 8 m it split into 160,000 draws, and every pass culls and levels each. A bin is numbered as
        // its first triangle is met, and binOf names each triangle's bin.
        for (var side = Side; ; side *= 2f) {
            bins.Clear();

            var filled = true;

            for (var triangle = 0; (triangle < triangleCount); triangle++) {
                var centre = (((((positions[((int)indices[(3 * triangle)])] + positions[((int)indices[((3 * triangle) + 1)])]) + positions[((int)indices[((3 * triangle) + 2)])]) / 3f) - low) / side);
                var key = BinKey(x: ((int)MathF.Floor(x: centre.X)), y: ((int)MathF.Floor(x: centre.Y)), z: ((int)MathF.Floor(x: centre.Z)));

                if (!bins.TryGetValue(key: key, value: out var bin)) {
                    if (bins.Count >= MostChunks) {
                        filled = false;
                        break;
                    }
                    bin = bins.Count;
                    bins.Add(key: key, value: bin);
                }
                binOf[triangle] = bin;
            }
            if (filled) { break; }
        }
        if (bins.Count == 1) { return new Pieces(whole: mesh); }

        // Each bin's triangles, in triangle order: its first triangle's place in `order` is starts[bin].
        var parts = bins.Count;
        var starts = scope.Buffer<int>(length: (parts + 1), clear: true);
        var order = scope.Buffer<int>(length: triangleCount);

        for (var triangle = 0; (triangle < triangleCount); triangle++) { starts[(binOf[triangle] + 1)]++; }
        for (var part = 0; (part < parts); part++) { starts[(part + 1)] += starts[part]; }

        var filledTo = scope.Buffer<int>(length: parts, clear: true);

        for (var triangle = 0; (triangle < triangleCount); triangle++) {
            var part = binOf[triangle];

            order[(starts[part] + filledTo[part]++)] = triangle;
        }

        var vertexCounts = scope.Buffer<int>(length: parts, clear: true);
        var seen = scope.Buffer<int>(length: positions.Length, clear: true);
        var vertexCount = 0;
        for (var part = 0; part < parts; part++) {
            for (var at = starts[part]; (at < starts[(part + 1)]); at++) {
                foreach (var index in indices.Slice(3 * order[at], 3)) {
                    var source = (int)index;
                    if (seen[source] == part + 1) { continue; }
                    seen[source] = part + 1;
                    vertexCounts[part]++;
                }
            }
            vertexCount += vertexCounts[part];
        }

        var joinedPositions = RentedScope.Allocate<Vector3>(mesh.Products, vertexCount);
        var joinedNormals = RentedScope.Allocate<Vector3>(mesh.Products, normals.IsEmpty ? 0 : vertexCount);
        var joinedIndices = RentedScope.Allocate<uint>(mesh.Products, indices.Length);
        var joinedMaterials = RentedScope.Allocate<uint>(mesh.Products, materials.Length);
        var chunks = new SdfMesh[parts];
        var localOf = scope.Buffer<int>(length: positions.Length);
        var sourceSites = mesh.Sites();
        var siteOf = scope.Buffer<int>(length: positions.Length);
        siteOf.GetSpan().Fill(value: -1);
        seen.GetSpan().Clear();
        var vertexBase = 0;
        var triangleBase = 0;
        for (var part = 0; part < parts; part++) {
            var binTriangles = (starts[(part + 1)] - starts[part]);
            var localIndices = RentedScope.Allocate<uint>(mesh.Products, 3 * binTriangles);
            var localSites = RentedScope.Allocate<int>(mesh.Products, vertexCounts[part]);
            var count = 0;
            for (var at = 0; at < binTriangles; at++) {
                var triangle = order[(starts[part] + at)];
                if (joinedMaterials.Length > 0) { joinedMaterials.Span[triangleBase + at] = materials[triangle]; }
                for (var corner = 0; corner < 3; corner++) {
                    var source = (int)indices[3 * triangle + corner];
                    if (seen[source] != part + 1) {
                        seen[source] = part + 1;
                        localOf[source] = count;
                        var vertex = vertexBase + count;
                        ref var site = ref siteOf[sourceSites.Span[source]];
                        if (site < vertexBase) { site = vertex; }
                        localSites.Span[count++] = site - vertexBase;
                        joinedPositions.Span[vertex] = positions[(int)source];
                        if (joinedNormals.Length > 0) { joinedNormals.Span[vertex] = normals[(int)source]; }
                    }
                    localIndices.Span[3 * at + corner] = (uint)localOf[source];
                    joinedIndices.Span[3 * (triangleBase + at) + corner] = (uint)(vertexBase + localOf[source]);
                }
            }
            chunks[part] = new SdfMesh(
                joinedPositions.Slice(vertexBase, count), localIndices,
                joinedNormals.Length == 0 ? default : joinedNormals.Slice(vertexBase, count),
                joinedMaterials.Length == 0 ? default : joinedMaterials.Slice(triangleBase, binTriangles)) {
                Products = mesh.Products?.Child(), BakeCell = mesh.BakeCell, BakedSites = localSites,
            };
            vertexBase += count;
            triangleBase += binTriangles;
        }
        return new Pieces(chunks: chunks, joined: new SdfMesh(joinedPositions, joinedIndices, joinedNormals, joinedMaterials) { Products = mesh.Products, BakeCell = mesh.BakeCell });
    }

    /// <summary>A merged surface cut into pieces that are levelled independently (<see cref="Split"/>): each piece's open
    /// edges stay fixed through its collapse, so the pieces' levels meet edge for edge whichever thread levels each and in
    /// whatever order. A piece is levelled once (<see cref="Level"/>); the pieces are joined once every one is
    /// (<see cref="Join"/>). Distinct pieces may be levelled on different threads at once.</summary>
    public sealed class Pieces {
        private readonly SdfMesh[] m_pieces;
        // The pieces' merged surface as one mesh, whose attributes the pieces view in order and which takes the levelled
        // pieces as its chunks; null for one whole piece.
        private readonly SdfMesh? m_joined;
        private readonly int[] m_vertexCounts;

        internal Pieces(SdfMesh whole) {
            m_pieces = [whole];
            m_vertexCounts = [whole.VertexCount];
        }
        internal Pieces(SdfMesh[] chunks, SdfMesh joined) {
            m_pieces = chunks;
            m_joined = joined;
            m_vertexCounts = [.. chunks.Select(selector: static chunk => chunk.VertexCount)];
        }

        /// <summary>Gets the number of pieces, at least one.</summary>
        public int Count => m_pieces.Length;

        /// <summary>Gets a piece's triangle count, before or after it is levelled (levels keep a piece's own triangles).</summary>
        /// <param name="part">The piece, from zero below <see cref="Count"/>.</param>
        /// <returns>The triangle count.</returns>
        public int TriangleCount(int part) => m_pieces[part].TriangleCount;

        /// <summary>Levels one piece in place (<see cref="SdfMeshCollapse.Levels"/>).</summary>
        /// <param name="part">The piece, from zero below <see cref="Count"/>; each is levelled once.</param>
        /// <param name="preserveFeatures">Whether coarser levels limit crease and material-edge error to the largest bake-cell
        /// dimension divided by 8.</param>
        /// <param name="owner">The workspace owner charged for the collapse's tables, or <see langword="null"/> for none.</param>
        /// <param name="allocator">The native allocator the collapse's lists come from, or <see langword="null"/> to rent
        /// them.</param>
        /// <param name="helpersIdle">Whether other threads would help the collapse's measures now
        /// (<see cref="SdfMeshCollapse.Levels"/>), or <see langword="null"/> to ask the runtime's thread pool.</param>
        public void Level(int part, bool preserveFeatures = false, IAllocationObserver? owner = null, IAllocator? allocator = null, Func<bool>? helpersIdle = null) {
            var levelled = SdfMeshCollapse.Levels(allocator: allocator, helpersIdle: helpersIdle, mesh: m_pieces[part], owner: owner, preserveFeatures: preserveFeatures);

            m_pieces[part] = ((m_joined is null) ? levelled : (levelled with { BakedSites = null }));
        }

        /// <summary>Returns the levelled surface: the whole piece itself, or the chunks as one mesh whose
        /// <see cref="SdfMesh.Chunks"/> are the pieces in order. Called once every piece is levelled.</summary>
        /// <returns>The levelled mesh.</returns>
        public SdfMesh Join() {
            if (m_joined is not { } joined) { return m_pieces[0]; }
            // A chunk whose levels made vertices holds them past its own, and a clustered chunk holds its own triangles in
            // its clusters' order (SdfMeshCollapse), so the joined mesh is joined again from the chunks, keeping them views
            // of its attributes in order.
            for (var part = 0; (part < m_pieces.Length); part++) {
                if ((m_pieces[part].VertexCount != m_vertexCounts[part]) || (m_pieces[part].Clusters is not null)) { return SdfMeshChunks.Join(chunks: m_pieces, products: joined.Products); }
            }
            return (joined with { Chunks = m_pieces });
        }
    }

    /// <summary>Joins chunks' merged surfaces for whole-group queries. Only chunks are stored and drawn; the joined
    /// arrays are a CPU query view, never another resident GPU mesh. The joined mesh holds the vertex and triangle
    /// attributes once: its chunks are views of its positions, normals and triangle materials, in order, each keeping its
    /// own indices and levels, and a native copy keeps that sharing and drops the joined indices
    /// (<see cref="SdfMesh.StorageBytes"/>, <see cref="SdfMesh.Held.Indices"/>).</summary>
    /// <param name="chunks">The nonempty list of chunks, none of them skinned.</param>
    /// <param name="products">The transient result's owner, or null for a managed result.</param>
    /// <param name="grid">The vertex grid the chunks were coded on, the whole mesh's, which the mesh and every view
    /// carry; or <see langword="null"/> for chunks not yet coded, whose joined mesh takes its own box.</param>
    /// <returns>The whole-group mesh.</returns>
    public static SdfMesh Join(IReadOnlyList<SdfMesh> chunks, RentedScope? products = null, SdfMeshVertexGrid? grid = null) {
        ArgumentNullException.ThrowIfNull(chunks);
        if (chunks.Count == 0) { throw new ArgumentException(message: "A chunked mesh needs chunks.", paramName: nameof(chunks)); }
        var vertices = chunks.Sum(selector: static chunk => chunk.VertexCount);
        var triangles = chunks.Sum(selector: static chunk => chunk.TriangleCount);
        var positions = RentedScope.Allocate<Vector3>(products, vertices);
        var normals = RentedScope.Allocate<Vector3>(products, chunks[0].HasNormals ? vertices : 0);
        var indices = RentedScope.Allocate<uint>(products, 3 * triangles);
        var materials = RentedScope.Allocate<uint>(products, chunks[0].HasTriangleMaterials ? triangles : 0);
        var chunkIndices = new ReadOnlyMemory<uint>[chunks.Count];
        var vertex = 0;
        var triangle = 0;

        for (var at = 0; (at < chunks.Count); at++) {
            var chunk = chunks[at];
            using var held = chunk.Hold();
            var own = held.Indices.Span;

            held.Positions.Span.CopyTo(destination: positions.Span.Slice(start: vertex));
            if (normals.Length != 0) { held.Normals.Span.CopyTo(destination: normals.Span.Slice(start: vertex)); }
            if (materials.Length != 0) { held.TriangleMaterials.Span.CopyTo(destination: materials.Span.Slice(start: triangle)); }
            for (var index = 0; (index < own.Length); index++) { indices.Span[((3 * triangle) + index)] = (own[index] + ((uint)vertex)); }
            // A joined chunk keeps its own index array; a managed chunk's planes are arrays its hold never lets go.
            chunkIndices[at] = held.Indices;
            vertex += chunk.VertexCount;
            triangle += chunk.TriangleCount;
        }
        var views = new SdfMesh[chunks.Count];

        vertex = 0;
        triangle = 0;
        for (var index = 0; (index < views.Length); index++) {
            var chunk = chunks[index];

            views[index] = new SdfMesh(
                positions: positions.Slice(start: vertex, length: chunk.VertexCount),
                indices: chunkIndices[index],
                normals: ((normals.Length == 0) ? default : normals.Slice(start: vertex, length: chunk.VertexCount)),
                triangleMaterials: ((materials.Length == 0) ? default : materials.Slice(start: triangle, length: chunk.TriangleCount))) {
                Products = products,
                BakeCell = chunk.BakeCell,
                Clusters = chunk.Clusters,
                Levels = chunk.Levels,
                VertexGrid = (grid ?? chunk.VertexGrid),
            };
            vertex += chunk.VertexCount;
            triangle += chunk.TriangleCount;
        }

        var joined = new SdfMesh(positions: positions, indices: indices, normals: normals, triangleMaterials: materials) { Products = products, BakeCell = chunks[0].BakeCell, Chunks = views };

        return ((grid is { } coded) ? (joined with { VertexGrid = coded }) : joined);
    }
}
