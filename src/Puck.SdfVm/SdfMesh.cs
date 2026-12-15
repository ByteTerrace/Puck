using Puck.Abstractions.Jobs;
using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.SignedDistance;
using Puck.SignedDistance.Baking;
using Puck.Maths;

namespace Puck.SdfVm;

/// <summary>An indexed triangle list in object space: opaque geometry a frame draws beside its SDF program.</summary>
/// <remarks>Triangles wind counter-clockwise seen from their front, in the right-handed convention of
/// <see cref="Puck.Abstractions.Cameras.ViewProjection"/>. A world prototype's inline mesh becomes one, placed by its
/// placements and stamps, and so does each group the mesh-path bake contours (<see cref="SdfMeshPathBake"/>), which also
/// carries each vertex's normal and each triangle's palette entry, and, for a group whose shapes ride slots of their own,
/// each vertex's member (<see cref="Members"/>). The mesh pass rasterizes it.</remarks>
public sealed partial record SdfMesh {
    // Transient stage planes share one explicit owner until their last consumer has copied the published mesh.
    internal Puck.Abstractions.Memory.RentedScope? Products { get; init; }
    // A cut or merge can pass its weld to the next bake stage. Published meshes need only their planes.
    internal ReadOnlyMemory<int>? BakedSites { get; init; }
    /// <summary>Numbers exact positions by the first vertex at each position, in vertex order.</summary>
    /// <param name="positions">The positions to weld.</param>
    /// <returns>One canonical vertex index per position.</returns>
    public static int[] WeldSites(ReadOnlySpan<Vector3> positions) => SdfMeshWeld.Sites(positions);

    internal ReadOnlyMemory<int> Sites(Puck.Abstractions.Memory.RentedScope scope) {
        if (BakedSites is { } held) { return held; }
        using var weld = new SdfMeshWeld(m_positions.Length, scope.Allocator, scope.Owner);
        var sites = scope.Buffer<int>(m_positions.Length);
        var positions = m_positions.Span;
        for (var vertex = 0; vertex < sites.Length; vertex++) { sites[vertex] = weld.Site(positions[vertex], vertex); }
        return sites.Memory;
    }

    /// <summary>The actual contour lattice spacing in object space; zero for an authored triangle mesh.</summary>
    public Vector3 BakeCell { get; init; }
    /// <summary>Gets the independently drawn pieces of a large static union; empty for a single mesh. Only the pieces
    /// enter the mesh region, the irradiance scene and the store. An offline mesh's own triangles concatenate their merged
    /// surfaces for whole-group queries; a published one keeps no joined indices (<see cref="Held.Indices"/>).</summary>
    public IReadOnlyList<SdfMesh> Chunks { get; init; } = [];
    /// <summary>Gets how many independently drawn meshes the mesh is: its <see cref="Chunks"/>, or one, itself.</summary>
    public int PieceCount => Math.Max(val1: 1, val2: Chunks.Count);
    /// <summary>Gets the clusters the mesh is drawn in inside its draw, whose triangles its own and its first levels lie
    /// cluster by cluster in (<see cref="SdfMeshClusters"/>); <see langword="null"/> for a mesh drawn whole.</summary>
    public SdfMeshClusters? Clusters { get; init; }

    /// <summary>Returns one independently drawn mesh of the mesh: a chunk, or the mesh itself when it has none.</summary>
    /// <param name="index">The piece, below <see cref="PieceCount"/>.</param>
    /// <returns>The piece.</returns>
    public SdfMesh Piece(int index) => ((Chunks.Count == 0) ? this : Chunks[index]);

    // Refuses a chunked mesh where one piece is meant: the doors a mesh enters the mesh region by (SdfMeshDraw.Mesh,
    // SdfWorldTables.NameMeshesAhead), since the region places and lands a mesh's own words, the irradiance scene and the
    // shadows trace a draw's mesh whole, and a published chunked mesh keeps no joined triangles. A null mesh, a default
    // draw's, passes.
    internal static SdfMesh RequirePiece(SdfMesh mesh, string paramName) {
        if ((mesh is not null) && (mesh.Chunks.Count != 0)) {
            throw new ArgumentException(message: $"One piece of a chunked mesh (SdfMesh.Piece) is drawn or named ahead, never the chunked mesh, whose {mesh.Chunks.Count} pieces each enter the mesh region as a mesh of their own.", paramName: paramName);
        }
        return mesh!;
    }

    /// <summary>Gets whether the triangles are outward-wound pieces of closed surfaces, so a face turned from a light is
    /// where that light leaves a solid: true for every baked mesh, and for an authored mesh whose triangles close a volume
    /// (<c>WorldPlacementStamper.MeshOf</c>); false for an authored sheet or soup, which is drawn in both windings and
    /// bounds no solid.</summary>
    public bool Encloses { get; init; } = true;

    /// <summary>Creates a mesh, refusing a malformed index list, a non-finite vertex, or a vertex or triangle attribute
    /// of the wrong length.</summary>
    /// <param name="positions">The object-space vertex positions.</param>
    /// <param name="indices">Three vertex indices per triangle.</param>
    /// <param name="normals">One object-space normal per vertex, which the hit's normal interpolates across a triangle,
    /// or empty for each triangle's face normal.</param>
    /// <param name="triangleMaterials">One palette entry per triangle, added to its draw's material, or empty for the
    /// draw's material on every triangle.</param>
    /// <param name="members">The slots besides its draw's frame slot whose motion carries some of its vertices, at most
    /// <see cref="MaxMembers"/>, or none.</param>
    /// <param name="vertexMembers">One entry per vertex: the index in <paramref name="members"/> of the member it rides, or
    /// <see cref="NoMember"/> for one that rides its draw; empty when every vertex rides its draw.</param>
    /// <exception cref="ArgumentException">The index count is zero or not a multiple of three, the mesh has more than
    /// <see cref="MaxTriangles"/> triangles, an index names no vertex, a position, normal or member pose is not finite,
    /// an attribute is neither empty nor one per vertex (one per triangle for <paramref name="triangleMaterials"/>), the
    /// mesh has more than <see cref="MaxMembers"/> members, a vertex names no member, or an influence is not
    /// canonical.</exception>
    /// <param name="influences">One second-owner tuple per skinned vertex, each canonical
    /// (<see cref="SdfMeshInfluence.Canonical"/>), or empty for rigid members.</param>
    public SdfMesh(ReadOnlyMemory<Vector3> positions, ReadOnlyMemory<uint> indices, ReadOnlyMemory<Vector3> normals = default, ReadOnlyMemory<uint> triangleMaterials = default, ReadOnlyMemory<SdfMeshMember> members = default, ReadOnlyMemory<byte> vertexMembers = default, ReadOnlyMemory<SdfMeshInfluence> influences = default) : this(new Construction(positions, indices, normals, triangleMaterials, members, vertexMembers, influences).Complete()) { }

    internal SdfMesh(Construction check) {
        if (!check.Finished) { throw new InvalidOperationException("Mesh validation has not finished."); }
        Influences = check.Influences;
        m_positions = check.Positions;
        PositionLow = check.Low;
        PositionHigh = check.High;
        m_indices = check.Indices;
        m_triangleCount = (m_indices.Length / 3);
        m_normals = check.Normals;
        m_triangleMaterials = check.TriangleMaterials;
        Members = check.Members;
        VertexMembers = check.VertexMembers;
    }

    // Both entry points validate the very same immutable planes in the same order. The bake can stop between
    // blocks, retaining the exact running extrema until every referenced vertex and attribute has been checked.
    internal sealed class Construction(ReadOnlyMemory<Vector3> positions, ReadOnlyMemory<uint> indices, ReadOnlyMemory<Vector3> normals = default, ReadOnlyMemory<uint> triangleMaterials = default, ReadOnlyMemory<SdfMeshMember> members = default, ReadOnlyMemory<byte> vertexMembers = default, ReadOnlyMemory<SdfMeshInfluence> influences = default) : IResumableWork {
        private SdfLatticeSteps? m_check;
        internal bool Finished { get; private set; }
        internal Vector3 Low { get; private set; }
        internal Vector3 High { get; private set; }
        internal ReadOnlyMemory<Vector3> Positions { get; } = positions;
        internal ReadOnlyMemory<uint> Indices { get; } = indices;
        internal ReadOnlyMemory<Vector3> Normals { get; } = normals;
        internal ReadOnlyMemory<uint> TriangleMaterials { get; } = triangleMaterials;
        internal ReadOnlyMemory<SdfMeshMember> Members { get; } = members;
        internal ReadOnlyMemory<byte> VertexMembers { get; } = vertexMembers;
        internal ReadOnlyMemory<SdfMeshInfluence> Influences { get; } = influences;

        internal Construction Complete() {
            while (!Advance(WorkBudget.Unbounded)) { }
            return this;
        }

        public bool Advance(WorkBudget budget) => (m_check ??= new SdfLatticeSteps(Check())).Advance(budget);

        internal IEnumerable<bool> Check() {
            if (!Influences.IsEmpty && ((Influences.Length != Positions.Length) || (VertexMembers.Length != Positions.Length))) { throw new ArgumentException(message: "Influences require one complete member tuple per vertex.", paramName: "influences"); }
            for (var i = 0; i < Influences.Length; i++) {
                if ((i & 2047) == 2047) { yield return false; }
                var influence = Influences.Span[i];
                if (!influence.Canonical) { throw new ArgumentException(message: "A vertex whose share leaves one owner rides that owner first, with the rigid influence (SdfMeshSkinTuple.Of).", paramName: "influences"); }
                if ((influence.Second != NoMember) && (influence.Second >= Members.Length)) { throw new ArgumentException(message: "An influence names no member.", paramName: "influences"); }
                if (!float.IsFinite(f: influence.Gradient.LengthSquared())) { throw new ArgumentException(message: "An influence gradient must be finite.", paramName: "influences"); }
            }
            if (
                Indices.IsEmpty ||
                ((Indices.Length % 3) != 0)
            ) {
                throw new ArgumentException(
                    message: "A mesh needs at least one triangle and three indices per triangle.",
                    paramName: "indices"
                );
            }
            if ((Indices.Length / 3) > MaxTriangles) {
                throw new ArgumentException(
                    message: $"A mesh holds at most {MaxTriangles} triangles, each numbered by a value the mesh target's float holds exactly; this one has {(Indices.Length / 3)}.",
                    paramName: "indices"
                );
            }

            var low = new Vector3(value: float.PositiveInfinity);
            var high = new Vector3(value: float.NegativeInfinity);

            for (var i = 0; i < Positions.Length; i++) {
                if ((i & 2047) == 2047) { yield return false; }
                var position = Positions.Span[i];
                if (!VectorFunctions.IsFinite(vector: position)) {
                    throw new ArgumentException(
                        message: "Every mesh position must be finite.",
                        paramName: "positions"
                    );
                }

                low = Vector3.Min(value1: low, value2: position);
                high = Vector3.Max(value1: high, value2: position);
            }
            for (var i = 0; i < Indices.Length; i++) {
                if ((i & 2047) == 2047) { yield return false; }
                var index = Indices.Span[i];
                if (index >= ((uint)Positions.Length)) {
                    throw new ArgumentException(
                        message: $"Index {index} names no vertex of the {Positions.Length} the mesh has.",
                        paramName: "indices"
                    );
                }
            }

            RequireAttribute(
                count: Normals.Length,
                expected: Positions.Length,
                name: "normals",
                per: "vertex"
            );
            RequireAttribute(
                count: TriangleMaterials.Length,
                expected: (Indices.Length / 3),
                name: "triangleMaterials",
                per: "triangle"
            );

            for (var i = 0; i < Normals.Length; i++) {
                if ((i & 2047) == 2047) { yield return false; }
                var normal = Normals.Span[i];
                if (!VectorFunctions.IsFinite(vector: normal)) {
                    throw new ArgumentException(
                        message: "Every mesh normal must be finite.",
                        paramName: "normals"
                    );
                }
            }

            RequireAttribute(
                count: VertexMembers.Length,
                expected: Positions.Length,
                name: "vertexMembers",
                per: "vertex"
            );
            if (Members.Length > MaxMembers) {
                throw new ArgumentException(
                    message: $"A mesh's vertices ride at most {MaxMembers} members; this one has {Members.Length}.",
                    paramName: "members"
                );
            }
            for (var i = 0; i < Members.Length; i++) {
                if ((i & 2047) == 2047) { yield return false; }
                var member = Members.Span[i];
                if (!VectorFunctions.IsFinite(vector: member.Position) || !VectorFunctions.IsFinite(rotation: member.Orientation)) {
                    throw new ArgumentException(
                        message: "Every member's pose must be finite.",
                        paramName: "members"
                    );
                }
            }
            for (var i = 0; i < VertexMembers.Length; i++) {
                if ((i & 2047) == 2047) { yield return false; }
                var member = VertexMembers.Span[i];
                if ((member != NoMember) && (member >= Members.Length)) {
                    throw new ArgumentException(
                        message: $"Vertex member {member} names none of the {Members.Length} the mesh has.",
                        paramName: "vertexMembers"
                    );
                }
            }

            Low = low;
            High = high;
            Finished = true;
        }
    }

    /// <summary>The most triangles a mesh holds: the mesh pass writes a covered pixel's triangle as a float, which holds
    /// every whole number up to 2^24 exactly, so the last triangle is 2^24 - 1.</summary>
    public const int MaxTriangles = (1 << 24);
    /// <summary>The most members a mesh's vertices ride (<see cref="SdfSkinLimits.MaxMembers"/>): a vertex names its
    /// member in a byte, and this value is <see cref="NoMember"/>.</summary>
    public const int MaxMembers = SdfSkinLimits.MaxMembers;
    /// <summary>The vertex member of a vertex that rides its draw rather than a member.</summary>
    public const byte NoMember = byte.MaxValue;

    // The mesh's planes, with its joined indices (m_indices) and its levels': read through a hold (Held), which keeps a
    // published mesh's planes resident while they are read (SdfMesh.Restore.cs).
    private readonly ReadOnlyMemory<Vector3> m_positions;
    private readonly ReadOnlyMemory<Vector3> m_normals;
    private readonly ReadOnlyMemory<uint> m_triangleMaterials;

    // Three vertex indices per triangle; a published chunked mesh keeps none, its chunks holding its triangles.
    private ReadOnlyMemory<uint> JoinedIndices => (m_joinedIndicesOmitted
        ? throw new InvalidOperationException(message: "A published chunked mesh keeps no joined indices; read its chunks' triangles.")
        : m_indices);
    /// <summary>Gets the vertex count.</summary>
    public int VertexCount => m_positions.Length;
    /// <summary>Gets the index count, three a triangle; a chunked mesh's is its chunks' together.</summary>
    public int IndexCount => (3 * m_triangleCount);
    /// <summary>Gets whether the mesh carries one normal per vertex.</summary>
    public bool HasNormals => !m_normals.IsEmpty;
    /// <summary>Gets whether the mesh carries one palette entry per triangle.</summary>
    public bool HasTriangleMaterials => !m_triangleMaterials.IsEmpty;
    /// <summary>Gets the least corner of the box the positions span, object space.</summary>
    public Vector3 PositionLow { get; }
    /// <summary>Gets the greatest corner of the box the positions span, object space.</summary>
    public Vector3 PositionHigh { get; }
    /// <summary>Gets the grid the mesh region codes the mesh's vertices on (<see cref="SdfMeshVertexGrid"/>): the box of
    /// its whole mesh for a chunk, so the vertices its chunks share code alike, and its own box otherwise. A published
    /// mesh's positions and normals are what this grid decodes (<see cref="NativeCopy"/>), so the host reads what the
    /// region draws.</summary>
    public SdfMeshVertexGrid VertexGrid {
        get => (m_vertexGrid ?? SdfMeshVertexGrid.Of(low: PositionLow, high: PositionHigh));
        init => m_vertexGrid = value;
    }
    private readonly SdfMeshVertexGrid? m_vertexGrid;
    /// <summary>Gets the triangle count; a chunked mesh's is its chunks' together.</summary>
    public int TriangleCount => m_triangleCount;
    /// <summary>Gets the slots besides its draw's frame slot whose motion carries some of its vertices, or none.</summary>
    public ReadOnlyMemory<SdfMeshMember> Members { get; }
    /// <summary>Gets each vertex's index in <see cref="Members"/>, or <see cref="NoMember"/> for a vertex that rides its
    /// draw; none when every vertex rides its draw.</summary>
    public ReadOnlyMemory<byte> VertexMembers { get; }
    /// <summary>Gets the second-owner tuple per skinned vertex; empty for rigid skinning.</summary>
    public ReadOnlyMemory<SdfMeshInfluence> Influences { get; }
    /// <summary>Gets the mesh's coarser levels of detail, finest first, each a triangle list over this mesh's own vertices
    /// (<see cref="SdfMeshCollapse"/>); none for a mesh drawn at its own triangles alone. The mesh's own triangles are
    /// its level zero, which every query reads; the irradiance trace reads the coarsest level within
    /// <see cref="SdfMeshIrradiance.TraceError"/>.</summary>
    /// <exception cref="ArgumentException">A level's triangles name no vertex, its triangle materials are not one per
    /// triangle when the mesh carries them (or present when it does not), its error is negative, not finite or smaller
    /// than a finer level's, or the levels and the mesh together hold more than <see cref="MaxTriangles"/>
    /// triangles.</exception>
    public IReadOnlyList<SdfMeshLevel> Levels {
        get => m_levels;
        init {
            ArgumentNullException.ThrowIfNull(value);

            var triangles = ((long)TriangleCount);
            var error = 0f;

            foreach (var level in value) {
                ArgumentNullException.ThrowIfNull(level);

                if ((level.IndexCount == 0) || ((level.IndexCount % 3) != 0) || (level.MaterialCount != (m_triangleMaterials.IsEmpty ? 0 : level.TriangleCount))) {
                    throw new ArgumentException(message: "A level holds at least one triangle, three indices a triangle and one triangle material a triangle when its mesh carries them.", paramName: nameof(Levels));
                }
                if (!float.IsFinite(f: level.Error) || (level.Error < error)) {
                    throw new ArgumentException(message: $"A level's error is finite and no smaller than a finer level's; {level.Error} follows {error}.", paramName: nameof(Levels));
                }
                foreach (var index in level.UnheldIndices.Span) {
                    if (index >= ((uint)m_positions.Length)) {
                        throw new ArgumentException(message: $"Level index {index} names no vertex of the {m_positions.Length} the mesh has.", paramName: nameof(Levels));
                    }
                }

                error = level.Error;
                triangles += level.TriangleCount;
            }
            if (triangles > MaxTriangles) {
                throw new ArgumentException(message: $"A mesh and its levels hold at most {MaxTriangles} triangles, each numbered by a value the mesh target's float holds exactly; these hold {triangles}.", paramName: nameof(Levels));
            }

            m_levels = value;
            m_levelledTriangleCount = ((int)triangles);
        }
    }
    /// <summary>Gets the triangles every level holds together, the mesh's own first: the triangles its region words
    /// hold, numbered from zero in that order.</summary>
    public int LevelledTriangleCount => ((m_levels.Count == 0) ? TriangleCount : m_levelledTriangleCount);

    /// <summary>Returns a level's range among this mesh's triangles, the base mesh first and coarser levels after it.</summary>
    /// <param name="level">Zero for the base mesh, one for its first coarser level; a level past the coarsest selects
    /// the coarsest.</param>
    /// <returns>The first triangle in the concatenated levels and the chosen level's triangle count.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="level"/> is negative.</exception>
    public (int FirstTriangle, int TriangleCount) LevelOf(int level) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: level);
        var levels = Levels;
        var chosen = Math.Min(val1: level, val2: levels.Count);
        var first = 0;
        var count = TriangleCount;

        for (var at = 0; (at < chosen); at++) {
            first += count;
            count = levels[at].TriangleCount;
        }
        return (first, count);
    }

    private readonly IReadOnlyList<SdfMeshLevel> m_levels = [];
    // The mesh's and its levels' triangles together, set with the levels.
    private readonly int m_levelledTriangleCount;
    private readonly ReadOnlyMemory<uint> m_indices;
    private readonly int m_triangleCount;
    // Whether this is a published chunked mesh, whose joined indices were never copied (SdfMesh.Storage.cs).
    private readonly bool m_joinedIndicesOmitted;

    /// <summary>Renumbers a triangle list's vertices in the order the list first names them: the one compaction a subset
    /// of a mesh's triangles takes to carry only the vertices it reaches.</summary>
    /// <param name="indices">The triangle list, three vertex indices a triangle.</param>
    /// <param name="remap">One entry per vertex of the mesh the list indexes, which receives each named vertex's new
    /// number and -1 for every other.</param>
    /// <param name="compacted">The list renumbered, as long as <paramref name="indices"/>.</param>
    /// <param name="sources">Each new vertex's index in the mesh, in new order; at least as long as the fewer of the
    /// list's indices and the mesh's vertices.</param>
    /// <returns>The count of vertices the list names.</returns>
    public static int CompactVertices(ReadOnlySpan<uint> indices, Span<int> remap, Span<uint> compacted, Span<int> sources) {
        remap.Fill(value: -1);

        var count = 0;

        for (var at = 0; (at < indices.Length); at++) {
            var vertex = ((int)indices[at]);

            if (remap[vertex] < 0) {
                remap[vertex] = count;
                sources[count++] = vertex;
            }
            compacted[at] = ((uint)remap[vertex]);
        }
        return count;
    }
    private static void RequireAttribute(int count, int expected, string name, string per) {
        if ((count != 0) && (count != expected)) {
            throw new ArgumentException(
                message: $"A mesh's {name} hold one entry per {per} ({expected}) or none; there are {count}.",
                paramName: name
            );
        }
    }
}
/// <summary>One coarser level of detail of a baked mesh (<see cref="SdfMesh.Levels"/>): a triangle list over the mesh's
/// own vertices, which a pass draws in the mesh's place where its error cannot show (<see cref="SdfMeshDetail"/>). Its
/// planes are read through its mesh's hold (<see cref="SdfMesh.Held.LevelIndices"/>).</summary>
public sealed record SdfMeshLevel {
    /// <summary>Initializes a new instance of the <see cref="SdfMeshLevel"/> class.</summary>
    /// <param name="Indices">Three vertex indices of the mesh per triangle.</param>
    /// <param name="TriangleMaterials">One palette entry per triangle, as the mesh's own are, or none for a mesh
    /// without them.</param>
    /// <param name="Error">The largest distance, in object units, from any vertex of the mesh's own triangles to the
    /// level's surface, measured to a triangle of the vertex's material within <see cref="SdfMeshCollapse"/>'s normal
    /// bound, and from any vertex or edge midpoint of a crease or a material's edge to that line as the level draws it:
    /// the most the level moves the surface, a crease or a material's edge.</param>
    public SdfMeshLevel(ReadOnlyMemory<uint> Indices, ReadOnlyMemory<uint> TriangleMaterials, float Error) {
        UnheldIndices = Indices;
        UnheldMaterials = TriangleMaterials;
        this.Error = Error;
    }

    // The level's planes, read through its mesh's hold (SdfMesh.Held.LevelIndices, LevelMaterials), which keeps them
    // resident while read; only the mesh's own storage reads them otherwise.
    internal ReadOnlyMemory<uint> UnheldIndices { get; init; }
    internal ReadOnlyMemory<uint> UnheldMaterials { get; init; }

    /// <summary>Gets the most the level moves the surface, a crease or a material's edge, in object units.</summary>
    public float Error { get; init; }
    /// <summary>Gets the level's triangle count.</summary>
    public int TriangleCount => (UnheldIndices.Length / 3);
    /// <summary>Gets the level's index count, three a triangle.</summary>
    public int IndexCount => UnheldIndices.Length;
    /// <summary>Gets the level's triangle material count: one a triangle, or none for a mesh without them.</summary>
    public int MaterialCount => UnheldMaterials.Length;
}
/// <summary>A slot whose motion carries some of a mesh's vertices (<see cref="SdfMesh.Members"/>): a shape of a baked group
/// riding a slot of its own beside the group's.</summary>
/// <param name="SlotOffset">The slot's number less the draw's frame slot (<see cref="SdfMeshDraw.FrameSlot"/>), which one
/// creation's emission keeps in every program.</param>
/// <param name="Position">Where the slot stood in the mesh's object space when the mesh was baked.</param>
/// <param name="Orientation">How it was turned there. A vertex riding the member is carried into the slot's frame by the
/// inverse of this pose, then out by the slot's transform in the frame that draws it.</param>
public readonly record struct SdfMeshMember(int SlotOffset, Vector3 Position, Quaternion Orientation);
/// <summary>The displacement a draw is moved by as it is drawn (<see cref="SdfDisplacement"/>: a height field's heights, a
/// sheet's node offsets): the handle the frame's sampled table holds its values at (<see cref="SdfProgram.Displacements"/>),
/// and the displacement itself, whose <see cref="SdfDisplacement.Bound"/> widens the draw's box to every point it can
/// move a vertex to. Two are equal when they name one handle of one displacement.</summary>
/// <param name="Handle">The values' handle in the frame's program.</param>
/// <param name="Source">The displacement.</param>
public readonly record struct SdfMeshDisplacement(int Handle, SdfDisplacement Source) {
    /// <summary>Returns the displacement a program's instance is drawn through.</summary>
    /// <param name="binding">The instance's binding.</param>
    /// <returns>The displacement.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="binding"/> is <see langword="null"/>.</exception>
    public static SdfMeshDisplacement Of(SdfDisplacementBinding binding) {
        ArgumentNullException.ThrowIfNull(argument: binding);

        return new(Handle: binding.Handle, Source: binding.Displacement);
    }
}
/// <summary>One placement of an <see cref="SdfMesh"/> in a frame.</summary>
/// <remarks>A draw's placement is read through one door, <see cref="PlacementIn"/>: a draw placed by its slot
/// (<see cref="PlacedBySlot"/>) carries its scale and no pose, since its frame slot's row in the frame's dynamic
/// transforms places it on the CPU as the kernels place it on the GPU (<c>sdfMeshPoseOf</c>). Such a draw compares
/// equal, and stages the same content, wherever its slot moves, so a body that only moved changes no draw.</remarks>
public readonly record struct SdfMeshDraw {
    // The generated record formatter would follow WithoutLook recursively.
    /// <inheritdoc/>
    public override string ToString() =>
        $"SdfMeshDraw {{ Entry = {Entry}, Piece = {Piece}, Tier = {Tier}, Band = {Band.Role}, Material = {Material}, Triangles = {(Mesh?.IndexCount ?? 0) / 3} }}";

    /// <summary>Initializes a new instance of the <see cref="SdfMeshDraw"/> struct.</summary>
    /// <param name="mesh">The triangles to draw: one piece, never a chunked mesh (<see cref="Mesh"/>).</param>
    /// <param name="objectToWorld">The object-to-world transform, in the row-vector convention of
    /// <see cref="Puck.Abstractions.Cameras.ViewProjection"/>. A draw placed by its slot (<see cref="PlacedBySlot"/>) keeps
    /// only its scale, the length of its first row; its pose is its slot's row.</param>
    /// <param name="material">The material-table index the triangles shade with, as an SDF hit's material does; a mesh
    /// with <see cref="SdfMesh.Held.TriangleMaterials"/> adds each triangle's entry to it.</param>
    /// <param name="identity">The host's picking identity, also the fallback motion key when <see cref="MotionIdentity"/>
    /// is absent. <see cref="SdfMeshHistory"/> observes the stable key and mesh at each staged index to seed previous
    /// matrices and invalidate GPU visibility/detail history together.</param>
    /// <exception cref="ArgumentException"><paramref name="mesh"/> has chunks.</exception>
    public SdfMeshDraw(SdfMesh mesh, Matrix4x4 objectToWorld, int material, object identity) {
        m_mesh = SdfMesh.RequirePiece(mesh: mesh, paramName: nameof(mesh));
        Matrix = objectToWorld;
        Material = material;
        Identity = identity;
    }

    /// <summary>Gets the triangles to draw: one piece, never a mesh with <see cref="SdfMesh.Chunks"/>, each of whose
    /// pieces is drawn by a draw of its own (<see cref="SdfMesh.Piece"/>, its index in <see cref="Piece"/>). Every reader
    /// takes a draw's mesh whole: the mesh region places and lands its words, the irradiance scene and the shadows trace
    /// it, and a published chunked mesh keeps no joined triangles to read.</summary>
    /// <exception cref="ArgumentException">The mesh has chunks.</exception>
    public SdfMesh Mesh {
        get => m_mesh;
        // Every with-expression's door, as the constructor is the other: no reader of a draw meets a chunked mesh.
        init => m_mesh = SdfMesh.RequirePiece(mesh: value, paramName: nameof(Mesh));
    }
    private readonly SdfMesh m_mesh;
    /// <summary>Gets the material-table index the triangles shade with. A draw that names a look entry
    /// (<see cref="Entry"/>) holds the offset its entry's material (<see cref="SdfMeshEntry.Material"/>) is taken by, a
    /// placed copy's palette offset; its look resolved (<see cref="WithLook"/>) holds the sum.</summary>
    public int Material { get; init; }
    // The look entry the draw names, plus one, so a default draw names none.
    private readonly int m_entry;
    /// <summary>Gets the look entry the draw names in its rows' entry table (<see cref="SdfMeshRows"/>), or -1 for a
    /// draw that holds its own look (<see cref="OwnLook"/>): its mesh, tier, trace, piece and band. A draw naming an entry
    /// holds none of those itself; every placement of a bake group names its group's entries, so a change of look
    /// rewrites the entries and no draw.</summary>
    public int Entry {
        get => (m_entry - 1);
        init => m_entry = checked((value + 1));
    }
    /// <summary>Gets whether the draw names a look entry (<see cref="Entry"/>) rather than holding its own look.</summary>
    public bool NamesEntry => (m_entry != 0);
    /// <summary>Gets the look a draw holds itself: its mesh, tier, trace, piece and band, with no material of its own,
    /// since the draw's material word is its whole material.</summary>
    public SdfMeshEntry OwnLook => new(band: Band, material: 0, mesh: Mesh, piece: Piece, tier: Tier, trace: Trace);
    /// <summary>Returns the draw as its look resolves it: the look's mesh, tier, trace, piece and band, and its material
    /// offset by the look's.</summary>
    /// <param name="look">The look the draw's entry holds.</param>
    /// <returns>The resolved draw, which still names its entry.</returns>
    public SdfMeshDraw WithLook(in SdfMeshEntry look) => (this with {
        Mesh = look.Mesh!, Material = unchecked((Material + look.Material)), Tier = look.Tier, Trace = look.Trace, Piece = look.Piece, Band = look.Band,
    });
    /// <summary>Gets the draw without its look: what its record holds, every field a look decides cleared.</summary>
    public SdfMeshDraw WithoutLook => (this with { Mesh = null!, Tier = -1, Trace = null, Piece = 0, Band = default });
    // Absolute palette indices supplied by the producer for host demand queries, without restoring triangle planes.
    // Null leaves the draw's root material as the demand hint. This metadata does not enter GPU rows or equality.
    internal IReadOnlyList<int>? MaterialIndices { get; init; }
    /// <summary>Gets the host's picking identity, also the fallback motion key when <see cref="MotionIdentity"/> is
    /// absent.</summary>
    public object Identity { get; init; }
    // The matrix the producer gave: the placement of a draw not placed by its slot, and only the scale of one that is.
    // Read through PlacementIn, FixedPlacement or SlotScale alone.
    private Matrix4x4 Matrix { get; init; }

    /// <summary>Gets whether the draw is placed by its slot: it rides its frame slot (<see cref="RidesSlot"/>) and moves
    /// (<see cref="IsDynamic"/>), so its slot's row is its placement and no pose of its own is kept or compared. A static
    /// draw riding a slot keeps its placement, which the static scene reads (<see cref="FixedPlacement"/>), and the
    /// producer moves the draw when it moves.</summary>
    public bool PlacedBySlot => (RidesSlot && IsDynamic);

    /// <summary>Returns the draw's object-to-world matrix in a frame: for a draw riding its frame slot, the slot's row
    /// at the draw's scale (the scale first, then the row's orientation and position, as <c>sdfMeshPoseOf</c> poses it
    /// and <see cref="SdfMeshBox.Ridden"/> places its box); for any other, the matrix it was given. This is the one door a
    /// CPU reader of a draw's placement goes through.</summary>
    /// <param name="transforms">The frame's dynamic transforms, as the region's transform rows hold them.</param>
    /// <returns>The matrix, in the row-vector convention of <see cref="Puck.Abstractions.Cameras.ViewProjection"/>. A slot
    /// outside <paramref name="transforms"/> places a draw riding it at the origin at its scale, which no kernel reads.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transforms"/> is <see langword="null"/>.</exception>
    public Matrix4x4 PlacementIn(IReadOnlyList<DynamicTransform> transforms) {
        ArgumentNullException.ThrowIfNull(argument: transforms);

        if (FrameSlot is not { } slot || (slot < 0)) {
            return Matrix;
        }

        var scale = Matrix4x4.CreateScale(scale: SlotScale);

        if (slot >= transforms.Count) {
            return scale;
        }

        var row = transforms[slot];

        return ((scale * Matrix4x4.CreateFromQuaternion(quaternion: row.Orientation)) * Matrix4x4.CreateTranslation(position: row.Position));
    }
    /// <summary>Gets the matrix of a draw not placed by its slot, which needs no frame to place it: a fixed placement,
    /// a static draw riding a slot (whose producer moves the draw when it moves), or an animated placement whose producer
    /// writes its matrix each frame. A static scene and an offline tool read it.</summary>
    /// <exception cref="InvalidOperationException">The draw is placed by its slot (<see cref="PlacedBySlot"/>): its
    /// placement is its slot's row, read through <see cref="PlacementIn"/>.</exception>
    public Matrix4x4 FixedPlacement => (PlacedBySlot
        ? throw new InvalidOperationException(message: "A draw placed by its slot is placed by its slot's row: read its placement through PlacementIn.")
        : Matrix);
    /// <summary>Returns the draw at another matrix: for a draw placed by its slot, at that matrix's scale.</summary>
    /// <param name="objectToWorld">The object-to-world transform.</param>
    /// <returns>The draw.</returns>
    public SdfMeshDraw PlacedAt(Matrix4x4 objectToWorld) => (this with { Matrix = objectToWorld });

    /// <summary>Returns whether two draws are the same placement of the same content: every field, except that a draw
    /// placed by its slot compares only its scale, its pose being its slot's row.</summary>
    /// <param name="other">The draw to compare.</param>
    /// <returns>Whether the draws are equal.</returns>
    public bool Equals(SdfMeshDraw other) =>
        ReferenceEquals(objA: Mesh, objB: other.Mesh) && (Material == other.Material) && (m_entry == other.m_entry) && Equals(objA: Identity, objB: other.Identity) &&
        Equals(objA: MotionIdentity, objB: other.MotionIdentity) && (IsDynamic == other.IsDynamic) && (Tier == other.Tier) &&
        ReferenceEquals(objA: Trace, objB: other.Trace) && (Piece == other.Piece) && (Glass == other.Glass) && (CastsNoShadow == other.CastsNoShadow) && (Preview == other.Preview) && (FrameSlot == other.FrameSlot) &&
        (UsesRootMaterialFrame == other.UsesRootMaterialFrame) && (ObjectKey == other.ObjectKey) && (EdgeKey == other.EdgeKey) && CarryRotation.Equals(other: other.CarryRotation) &&
        CarryTranslation.Equals(other: other.CarryTranslation) && CarryScale.Equals(obj: other.CarryScale) && ClipPlane.Equals(other: other.ClipPlane) &&
        (Displacement == other.Displacement) && (Bend == other.Bend) && (Thin == other.Thin) && (Band == other.Band) && (Audience == other.Audience) && (Incidental == other.Incidental) && (PlacedBySlot ? SlotScale.Equals(obj: other.SlotScale) : Matrix.Equals(other: other.Matrix));
    /// <summary>Returns a hash of the fields <see cref="Equals(SdfMeshDraw)"/> compares.</summary>
    /// <returns>The hash.</returns>
    public override int GetHashCode() =>
        HashCode.Combine(
            HashCode.Combine(RuntimeHelpers.GetHashCode(o: Mesh), Material, Identity, MotionIdentity, IsDynamic, FrameSlot, Glass, Piece),
            (PlacedBySlot ? SlotScale.GetHashCode() : Matrix.GetHashCode()),
            CarryTranslation,
            CarryScale,
            ClipPlane,
            Band,
            EdgeKey,
            HashCode.Combine(Bend, Thin, m_entry)
        );

    /// <summary>Gets a stable surface identity for motion history when the picking identity also carries changing pose metadata.</summary>
    public object? MotionIdentity { get; init; }
    /// <summary>Gets whether the draw's placement moves (a moving body or an animated placement), which the static scene
    /// leaves out (<see cref="IsStatic"/>).</summary>
    public bool IsDynamic { get; init; }
    /// <summary>Gets whether the draw belongs to the static scene, which the irradiance volume's probes and the distant
    /// shadow map hold while nothing in its staged record changes: an opaque draw of a mesh whose placement is not
    /// <see cref="IsDynamic"/> and whose surface reads nothing that moves outside its record. A skinned mesh
    /// (<see cref="SdfMesh.VertexMembers"/>), which reads its members' live slots, and a displaced draw
    /// (<see cref="Displacement"/>), which reads the frame's sampled values, are never static, whatever
    /// <see cref="IsDynamic"/> says. Glass neither blocks nor bounces the probes' rays, and a draw without a mesh draws
    /// nothing.</summary>
    public bool IsStatic => StaticWith(mesh: Mesh);
    // Whether the draw is static where it draws a mesh: a draw naming an entry asks with its look's mesh.
    internal bool StaticWith(SdfMesh? mesh) => ((mesh is not null) && mesh.VertexMembers.IsEmpty && (Displacement is null) && (Bend.Distance == 0f) && !IsDynamic && !Glass && (Audience == SdfMeshAudience.Neutral));
    /// <summary>Gets the draw's root-relative presentation bend.</summary>
    public SdfMeshBend Bend { get; init; }
    /// <summary>Gets how a view thins the draw by its distance (<see cref="SdfMeshThin"/>): a presentation cut each view
    /// makes, so the static scene still holds the draw whole.</summary>
    public SdfMeshThin Thin { get; init; }
    /// <summary>Gets the draw tag naming the views that may select the draw (<see cref="SdfMeshAudience"/>): neutral, the
    /// default, for every view. A draw disclosed to one audience is never <see cref="IsStatic"/>, since what every
    /// viewer reads alike (the irradiance volume, the distant shadow map, the far product) must hold nothing one viewer
    /// is withheld.</summary>
    public byte Audience { get; init; }
    /// <summary>Gets whether the draw is incidental to the world its residency draws: drawn there, but not something the
    /// world's own document places where it stands, such as a neighbour's authored mesh projected across a seam
    /// (<see cref="ISdfSceneEmitter.Incidental"/>, <see cref="SdfMeshInstance.Incidental"/>). It stays in the residency's
    /// static scene, which it lights and shadows like any other draw; only the world's far product
    /// (<see cref="SdfFarProduct"/>), named by its own document alone, leaves it out. No staged record or pass reads
    /// it.</summary>
    public bool Incidental { get; init; }
    /// <summary>Gets the detail tier the drawn mesh was baked at (<see cref="SdfMeshTier"/>), or -1 for a mesh no bake
    /// tiered (an authored mesh). It reports only, in the selection counts
    /// (<see cref="SdfWorldTables.DescribeSelection"/>): no staged record or pass reads it.</summary>
    public int Tier { get; init; } = -1;
    /// <summary>Gets the mesh the irradiance volume's static scene holds in place of the drawn mesh of the draw's
    /// placement: its bake group's floor where the bake admits the floor as the group's trace mesh
    /// (<see cref="SdfMeshPathBake"/>), so a draw whose mesh moves from tier to tier with the view or the memory budget
    /// leaves the scene standing; <see langword="null"/> holds the drawn mesh. Every piece of the placement names it,
    /// and the scene takes it once, at the placement's first piece (<see cref="Piece"/>). No staged record or pass reads
    /// it.</summary>
    public SdfMesh? Trace { get; init; }
    /// <summary>Gets which piece of its bake group's drawn mesh the draw draws (<see cref="SdfMesh.Piece"/>): zero for
    /// a whole mesh and for the first piece of a chunked one.</summary>
    public int Piece { get; init; }
    /// <summary>Gets whether the draw is glass (<see cref="SdfMeshBakeGroup.Glass"/>): the glass pass rasterizes it over
    /// the opaque image, the cascades integrate its authored shadow density, and the opaque mesh pass and the
    /// irradiance volume's static scene leave it out.</summary>
    public bool Glass { get; init; }
    /// <summary>Gets whether the draw casts no shadow (<see cref="SdfMeshBakeGroup.CastsNoShadow"/>): no shadow drawing
    /// selects it (<see cref="SdfMeshRecord.NoShadowFlag"/>) and its motion owes the world's shadows nothing, while every
    /// view still draws it. A static one stays in the irradiance volume's static scene, so it still bounces light and
    /// still hides a traced light from the probes behind it.</summary>
    public bool CastsNoShadow { get; init; }
    /// <summary>Gets whether the draw is a preview (<see cref="SdfMeshInstance.Preview"/>): only a view whose preview
    /// range holds its frame slot draws it (<see cref="SdfMeshRecord.PreviewFlag"/>, <see cref="SdfPreview"/>). A
    /// preview draw is dynamic and casts no shadow.</summary>
    public bool Preview { get; init; }
    /// <summary>Gets the dynamic-transform slot whose frame the mesh's object space is, or <see langword="null"/> for a
    /// mesh in no slot's frame: the shading places a material's layers in that frame and reads its lanes, as it does for
    /// a field hit of a shape riding the slot. A draw with a frame slot rides it (<see cref="RidesSlot"/>): it is placed
    /// at the slot's pose in the frame at <see cref="SlotScale"/>, scale first, then the slot's orientation and position
    /// (<see cref="PlacementIn"/>), which is what its staged record keeps instead of a matrix.</summary>
    public int? FrameSlot { get; init; }
    /// <summary>Gets whether the draw rides its frame slot (<see cref="FrameSlot"/>): its record holds its scale and
    /// not its matrix, and the kernels pose it from the slot's row, so the draw moving with its slot changes no
    /// record.</summary>
    public bool RidesSlot => (FrameSlot is >= 0);
    /// <summary>Gets the uniform scale of the draw's matrix, its first row's length: for a draw riding its slot, the
    /// scale its record holds and its slot's pose is taken at.</summary>
    public float SlotScale => new Vector3(x: Matrix.M11, y: Matrix.M12, z: Matrix.M13).Length();

    /// <summary>Gets whether materials use the root/member frame. False keeps material coordinates in world space,
    /// independently of the root slot used by skinning and portal membership.</summary>
    public bool UsesRootMaterialFrame { get; init; } = true;
    private readonly uint m_edgeKey;

    /// <summary>Gets the key of the object the draw belongs to, at most <see cref="SdfMeshRecord.ObjectKeyMask"/>: every
    /// draw of one object carries the same key (each chunk and tier of one bake group, every group of one placed copy, and
    /// every group of one object its program declares, <see cref="SdfInstanceRange.JoinsPreviousObject"/>), which field
    /// proximity reads to leave a pixel's own object out. Zero, the default, is one object shared by every draw that names
    /// none. It is presentation only.</summary>
    public uint ObjectKey { get; init; }
    /// <summary>Gets the key a view's edge search compares to find <c>edge.object</c> boundaries, at most
    /// <see cref="SdfMeshRecord.ObjectKeyMask"/>: <see cref="ObjectKey"/> unless set separately (as separately baked
    /// dynamic groups of one object are).</summary>
    public uint EdgeKey {
        get => ((m_edgeKey != 0u) ? m_edgeKey : ObjectKey);
        init => m_edgeKey = value;
    }
    /// <summary>Gets the rotation of the carry every world position and normal the draw resolves goes through last,
    /// after its matrix or its members' slots: identity for a draw drawn where it stands, a portal pair's turn for the
    /// copy of a body drawn through the pair.</summary>
    public Quaternion CarryRotation { get; init; } = Quaternion.Identity;

    /// <summary>Gets the translation of the carry, applied after <see cref="CarryRotation"/> and
    /// <see cref="CarryScale"/>.</summary>
    public Vector3 CarryTranslation { get; init; }

    /// <summary>Gets the carry's uniform scale, applied to a position after <see cref="CarryRotation"/>: one for a draw
    /// drawn where it stands, a portal pair's scale for the copy of a body drawn through a pair of two sizes. Normals
    /// only turn.</summary>
    public float CarryScale { get; init; } = 1f;

    /// <summary>Gets the world-space plane the draw is clipped by, <c>(n, d)</c>: a point where <c>dot(n, x) + d</c> is
    /// negative is not drawn, in any view or shadow. Zero, the default, draws everything; a body straddling a portal's
    /// glass is drawn clipped to the glass's front on each side.</summary>
    public Vector4 ClipPlane { get; init; }
    /// <summary>Gets the displacement the draw's mesh is moved by as it is drawn (a height field's heights over its baked
    /// reference, a sheet's node offsets over a mesh baked at rest), or
    /// <see langword="null"/> for a draw drawn as its mesh was baked.</summary>
    public SdfMeshDisplacement? Displacement { get; init; }
    /// <summary>Gets which of its bake group's resident detail tiers the draw stands for (<see cref="SdfMeshBand"/>):
    /// none, the default, for a draw every pass draws.</summary>
    public SdfMeshBand Band { get; init; }
    /// <summary>Gets whether the draw belongs to the static scene the irradiance volume traces: a static draw
    /// (<see cref="IsStatic"/>) that is not a group's floor standing beside its finer tier
    /// (<see cref="SdfMeshBand.IsFloor"/>), whose placement the finer tier's draw already gives the scene.</summary>
    public bool InStaticScene => (IsStatic && !Band.IsFloor);

    /// <summary>Returns whether two draws stage the same GPU record, bounds, picking identity and motion interpretation,
    /// including the exact bits of each floating-point field.</summary>
    /// <param name="other">The draw to compare.</param>
    /// <returns>Whether staging either draw gives the same content.</returns>
    public bool SameStagedContent(in SdfMeshDraw other) => Same(other: in other, groupMesh: false);
    /// <summary>Returns whether two draws place the same caster in a held drawing of the static scene (the distant shadow
    /// map): the same mesh, except that it may differ where both draws name one bake group's mesh at two tiers (the same
    /// non-null <see cref="Trace"/>, the group's floor), since that map's texel is far coarser than a tier's step; the same
    /// glass and shadow flags, audience, displacement and band; and the same world placement, carry and clip. An opaque
    /// caster's depth reads its record's placement, mesh and clip alone (<c>sdf-mesh-shadow.vert</c>), so its material is
    /// left out, and so is what only addresses a draw that is not placed by its slot (<see cref="PlacedBySlot"/>): its frame
    /// slot, its object and edge keys and its identities. Such a draw keeps its world placement in its matrix, which is the
    /// pose its frame slot's row holds when it rides one (a rigid copy's root row holds the copy's transform, whose matrix
    /// the draw carries). A copy that only moved in its roster or took another palette offset is the same caster; one
    /// whose pose moved is not. A draw placed by its slot compares as <see cref="SameStagedContent"/> does, but for the
    /// tier.</summary>
    /// <param name="other">The draw to compare.</param>
    /// <returns>Whether either draw places the same caster.</returns>
    public bool SameCaster(in SdfMeshDraw other) {
        if (PlacedBySlot || other.PlacedBySlot) { return Same(other: in other, groupMesh: true); }
        if (
            (!ReferenceEquals(objA: Mesh, objB: other.Mesh) && !((Trace is { } trace) && ReferenceEquals(objA: trace, objB: other.Trace))) ||
            (Glass != other.Glass) ||
            (CastsNoShadow != other.CastsNoShadow) ||
            (Preview != other.Preview) ||
            (IsDynamic != other.IsDynamic) ||
            (Audience != other.Audience) ||
            (Displacement != other.Displacement) ||
            (Band != other.Band) ||
            (BitConverter.SingleToInt32Bits(value: CarryScale) != BitConverter.SingleToInt32Bits(value: other.CarryScale))
        ) {
            return false;
        }

        var (leftMatrix, rightMatrix) = (Matrix, other.Matrix);
        var (leftRotation, rightRotation) = (CarryRotation, other.CarryRotation);
        var (leftShift, rightShift) = (CarryTranslation, other.CarryTranslation);
        var (leftClip, rightClip) = (ClipPlane, other.ClipPlane);

        return (
            Bitwise.Equal(left: in leftMatrix, right: in rightMatrix) &&
            Bitwise.Equal(left: in leftRotation, right: in rightRotation) &&
            Bitwise.Equal(left: in leftShift, right: in rightShift) &&
            Bitwise.Equal(left: in leftClip, right: in rightClip)
        );
    }
    /// <summary>Returns whether a draw's surface can stand elsewhere than another draw's inside the same box: it draws
    /// another mesh (one bake group's tier swap included, whose two meshes share a box to within a cell however their
    /// surfaces differ) or is cut by another clip plane. Only where neither changed does the displacement of a draw's box
    /// bound the displacement of its surface.</summary>
    /// <param name="other">The draw to compare, usually the one staged before.</param>
    /// <returns>Whether the surface may differ within the box.</returns>
    public bool Reshapes(in SdfMeshDraw other) {
        var clip = ClipPlane;
        var otherClip = other.ClipPlane;

        return (!ReferenceEquals(objA: Mesh, objB: other.Mesh) || (Bend != other.Bend) || !Bitwise.Equal(left: in clip, right: in otherClip));
    }
    /// <summary>Returns how a draw's staged content differs from another's: not at all, in its matrix alone, in the pose
    /// of a slot a static draw rides at one scale, or elsewhere, comparing exact bits as <see cref="SameStagedContent"/>
    /// does. A draw placed by its slot (<see cref="PlacedBySlot"/>) differs in its matrix only where its scale does.</summary>
    /// <param name="other">The draw to compare, usually the one staged before.</param>
    /// <returns>The difference.</returns>
    public SdfMeshDrawDifference StagedDifference(in SdfMeshDraw other) {
        if (!SameExceptMatrix(other: in other, groupMesh: false)) {
            return SdfMeshDrawDifference.Content;
        }
        if (SamePlacement(other: in other)) {
            return SdfMeshDrawDifference.None;
        }

        return ((RidesSlot && (BitConverter.SingleToUInt32Bits(value: SlotScale) == BitConverter.SingleToUInt32Bits(value: other.SlotScale)))
            ? SdfMeshDrawDifference.Slot
            : SdfMeshDrawDifference.Matrix);
    }

    private bool Same(in SdfMeshDraw other, bool groupMesh) => (SameExceptMatrix(other: in other, groupMesh: groupMesh) && SamePlacement(other: in other));
    // Whether two draws that agree in everything but their matrix place alike, by exact bits: a draw placed by its slot
    // by its scale alone (both draws are or are not, since SameExceptMatrix compares the slot and IsDynamic).
    private bool SamePlacement(in SdfMeshDraw other) {
        if (PlacedBySlot) {
            return (BitConverter.SingleToUInt32Bits(value: SlotScale) == BitConverter.SingleToUInt32Bits(value: other.SlotScale));
        }

        var leftMatrix = this.Matrix;
        var rightMatrix = other.Matrix;

        return Bitwise.Equal(left: in leftMatrix, right: in rightMatrix);
    }
    private bool SameExceptMatrix(in SdfMeshDraw other, bool groupMesh) {
        if (
            (!ReferenceEquals(objA: this.Mesh, objB: other.Mesh) && !(groupMesh && (this.Trace is { } trace) && ReferenceEquals(objA: trace, objB: other.Trace))) ||
            (this.Material != other.Material) ||
            (this.m_entry != other.m_entry) ||
            (this.Glass != other.Glass) ||
            (this.CastsNoShadow != other.CastsNoShadow) ||
            (this.Preview != other.Preview) ||
            (this.IsDynamic != other.IsDynamic) ||
            (this.FrameSlot != other.FrameSlot) ||
            (this.UsesRootMaterialFrame != other.UsesRootMaterialFrame) ||
            (this.ObjectKey != other.ObjectKey) ||
            (this.EdgeKey != other.EdgeKey) ||
            (this.Audience != other.Audience) ||
            !Equals(objA: this.MotionIdentity, objB: other.MotionIdentity) ||
            (BitConverter.SingleToInt32Bits(value: this.CarryScale) != BitConverter.SingleToInt32Bits(value: other.CarryScale)) ||
            (this.Displacement != other.Displacement) ||
            (this.Bend != other.Bend) ||
            (this.Thin != other.Thin) ||
            (this.Band != other.Band) ||
            !Equals(objA: this.Identity, objB: other.Identity)
        ) {
            return false;
        }

        var leftRotation = this.CarryRotation;
        var rightRotation = other.CarryRotation;
        var leftShift = this.CarryTranslation;
        var rightShift = other.CarryTranslation;
        var leftClip = this.ClipPlane;
        var rightClip = other.ClipPlane;

        return (
            Bitwise.Equal(left: in leftRotation, right: in rightRotation) &&
            Bitwise.Equal(left: in leftShift, right: in rightShift) &&
            Bitwise.Equal(left: in leftClip, right: in rightClip)
        );
    }

    /// <summary>Gets whether the draw's faces turned from a light are exactly where that light leaves a solid: its mesh
    /// encloses (<see cref="SdfMesh.Encloses"/>), no clip plane cuts it open, and its matrix keeps its winding. A shadow
    /// cascade's exit layer draws such a draw's faces turned from the light alone and every other draw whole, as a thin
    /// caster.</summary>
    public bool EnclosesSolid => (Mesh.Encloses && KeepsWinding);
    /// <summary>Gets whether no clip plane cuts the draw open and its placement keeps its mesh's winding: what its record
    /// says of <see cref="EnclosesSolid"/> (<see cref="SdfMeshRecord.WindingFlag"/>), which its look's mesh completes.</summary>
    public bool KeepsWinding => ((ClipPlane == Vector4.Zero) && (RidesSlot ? (SlotScale > 0f) : (Matrix.GetDeterminant() > 0f)));
}
/// <summary>How a draw's staged content differs from the draw staged before it (<see cref="SdfMeshDraw.StagedDifference"/>).</summary>
public enum SdfMeshDrawDifference : byte {
    /// <summary>The draws stage the same content.</summary>
    None,
    /// <summary>The draws differ in their object-to-world matrix alone: the same mesh, identities, flags, carry and clip,
    /// and a record that holds the matrix.</summary>
    Matrix,
    /// <summary>The draws ride one frame slot at one scale and differ only in the slot's pose: their records are the
    /// same, since a draw riding its slot is posed from the slot's row.</summary>
    Slot,
    /// <summary>The draws differ in something besides their matrix.</summary>
    Content,
}
/// <summary>
/// The raw word layouts of a residency's draw records and look entries (<see cref="SdfMeshRecord"/>) and of the mesh
/// region they address, each read as a structured buffer of uints so every backend reads the same word offsets. The
/// region holds each distinct <see cref="SdfMesh"/> once, however many draws share it, as its vertex section (its grid's
/// header, then <see cref="SdfMeshRecord.VertexWords"/> words a vertex, <see cref="SdfMeshVertexGrid"/>), its triangle
/// materials (one word each, for a mesh that has them) and its indices (one word each), its own triangles' first and then
/// each of its levels' (<see cref="SdfMesh.Levels"/>), so the triangles of every level are numbered together and a draw
/// chooses its level by the level it pushes above its index (<see cref="SdfKernelInterfaces.MeshLevelShift"/>,
/// <see cref="SdfMesh.LevelOf"/>). <see cref="Plan"/> lays an offline list's meshes out section by section past its
/// records, all vertices, then all triangle materials, then all indices, in the order their first draw names them; a
/// residency's tables place each mesh whole in the presentation's region, where it stays until the arena packs again
/// (<see cref="SdfMeshRegionArena"/>). An entry names its mesh's words either way.
/// <para>
/// A draw's look entry holds its mesh's word offsets, counted from the region's start, so a reader needs nothing but the
/// record and its entry to find a draw's triangles: its index <c>k</c> is the word at <c>indexWord + k</c>, and names the
/// vertex the section at <c>vertexWord</c> decodes (<c>sdfMeshVertexPosition</c>). A vertex without a normal holds a zero
/// normal word, and the entry's flags say which a mesh has. A mesh with members (<see cref="SdfMeshRecord.SkinFlag"/>)
/// keeps them past its indices: their count, then <see cref="SdfMeshRecord.MemberWords"/> words a member (its slot
/// offset, then its position and orientation), then <see cref="SdfMeshRecord.SkinVertexWords"/> per vertex carrying its
/// owners, share and gradient. A draw riding its frame slot (<see cref="SdfMeshDraw.RidesSlot"/>) holds its scale as its
/// pose; any other holds its affine matrix. No record holds a normal matrix: the kernels derive it from the pose. Every
/// word is whole, so no structured-buffer reader could disagree on padding.
/// </para>
/// </summary>
public static partial class SdfMeshRegion {
    /// <summary>The bytes of one draw's record (<see cref="SdfMeshRecord.DrawWords"/> words).</summary>
    public const int DrawBytes = (SdfMeshRecord.DrawWords * sizeof(uint));
    /// <summary>The most draws one region holds: the mesh pass pushes a draw's index in the bits below
    /// <see cref="SdfKernelInterfaces.MeshLevelShift"/>, and writes a covered pixel's draw plus one as a float, which holds
    /// 2^24 exactly.</summary>
    public const int MaxDraws = (1 << SdfKernelInterfaces.MeshLevelShift);
    /// <summary>The bytes of one index.</summary>
    public const int IndexBytes = sizeof(uint);

    /// <summary>Counts the region a list of draws needs.</summary>
    /// <param name="draws">The draws.</param>
    /// <returns>One record a draw plus the distinct meshes' vertices, triangle materials and indices, in bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draws"/> is <see langword="null"/>.</exception>
    public static ulong BytesOf(IReadOnlyList<SdfMeshDraw> draws) =>
        Plan(
            draws: draws,
            meshes: new Dictionary<SdfMesh, SdfMeshRegionMesh>(comparer: ReferenceEqualityComparer.Instance)
        ).Bytes;
    /// <summary>Places each distinct mesh of a list of draws in the region and returns the region's layout.</summary>
    /// <param name="draws">The draws.</param>
    /// <param name="meshes">The scratch map the placements are written into, keyed by reference; cleared first.</param>
    /// <returns>The region's layout.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draws"/> or <paramref name="meshes"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The list holds more than <see cref="MaxDraws"/> draws.</exception>
    /// <exception cref="OverflowException">The region holds more words than an <see cref="int"/> counts.</exception>
    public static SdfMeshRegionLayout Plan(IReadOnlyList<SdfMeshDraw> draws, Dictionary<SdfMesh, SdfMeshRegionMesh> meshes) {
        ArgumentNullException.ThrowIfNull(draws);
        ArgumentNullException.ThrowIfNull(meshes);

        if (draws.Count > MaxDraws) {
            throw new ArgumentException(
                message: $"A mesh region holds at most {MaxDraws} draws; the list holds {draws.Count}.",
                paramName: nameof(draws)
            );
        }


        meshes.Clear();

        var vertices = 0;
        var materials = 0;
        var indices = 0;
        var skins = 0;

        for (var draw = 0; (draw < draws.Count); draw++) {
            var mesh = draws[draw].Mesh;

            if (meshes.TryAdd(
                key: mesh,
                value: new SdfMeshRegionMesh(
                    IndexCount: mesh.IndexCount,
                    IndexWord: indices,
                    MaterialWord: materials,
                    VertexWord: vertices,
                    SkinWord: skins
                )
            )) {
                vertices = checked((vertices + VertexWordsOf(mesh: mesh)));
                materials = checked((materials + MaterialWordsOf(mesh: mesh)));
                indices = checked((indices + IndexWordsOf(mesh: mesh)));
                skins = checked((skins + SkinWordsOf(mesh: mesh)));
            }
        }

        _ = checked((((((draws.Count * SdfMeshRecord.DrawWords) + vertices) + materials) + indices) + skins));

        var layout = new SdfMeshRegionLayout(
            DrawCount: draws.Count,
            IndexCount: indices,
            MaterialCount: materials,
            VertexWords: vertices,
            SkinCount: skins
        );

        // The first pass counted each mesh's place within its section; a placement names absolute words.
        foreach (var mesh in meshes.Keys.ToArray()) {
            var counted = meshes[mesh];

            meshes[mesh] = new SdfMeshRegionMesh(
                IndexCount: counted.IndexCount,
                IndexWord: (layout.IndexWordOffset + counted.IndexWord),
                MaterialWord: (layout.MaterialWordOffset + counted.MaterialWord),
                VertexWord: (layout.VertexWordOffset + counted.VertexWord),
                SkinWord: (mesh.VertexMembers.IsEmpty ? 0 : (layout.SkinWordOffset + counted.SkinWord))
            );
        }

        return layout;
    }
    /// <summary>The words one mesh takes when its vertices, triangle materials, indices and members lie together, as a
    /// mesh region arena places it (<see cref="SdfMeshRegionArena"/>).</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns>Its words.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static int WordsOf(SdfMesh mesh) {
        ArgumentNullException.ThrowIfNull(mesh);

        return checked((((VertexWordsOf(mesh: mesh) + MaterialWordsOf(mesh: mesh)) + IndexWordsOf(mesh: mesh)) + SkinWordsOf(mesh: mesh)));
    }
    /// <summary>The words a mesh's vertex section takes: its grid's header, then <see cref="SdfMeshRecord.VertexWords"/>
    /// a vertex (<see cref="SdfMeshVertexGrid"/>).</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns>Its vertex section's words.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static int VertexWordsOf(SdfMesh mesh) {
        ArgumentNullException.ThrowIfNull(mesh);

        return checked((SdfMeshVertexGrid.HeaderWords + (mesh.VertexCount * SdfMeshRecord.VertexWords)));
    }
    /// <summary>The words the presentation's mesh region places for one mesh (<see cref="SdfMeshRegionStore"/>): every
    /// word of a mesh that owns its geometry (<see cref="WordsOf"/>), and the triangle materials alone of one renumbered
    /// from another (<see cref="SdfMesh.GeometrySource"/>), whose vertices, indices and members a draw reads from that
    /// other mesh's words.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns>The words placed for it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static int PlacedWordsOf(SdfMesh mesh) {
        ArgumentNullException.ThrowIfNull(mesh);

        return ((mesh.GeometrySource is null) ? WordsOf(mesh: mesh) : MaterialWordsOf(mesh: mesh));
    }
    /// <summary>The bytes a baked mesh takes of a region whose arena places it (<see cref="SdfMeshRegionArena"/>): its
    /// own words, or each of its chunks' where it is chunked, since the chunks are what draws name.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns>Its bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static long PlacedBytesOf(SdfMesh mesh) {
        ArgumentNullException.ThrowIfNull(mesh);

        var words = ((mesh.Chunks.Count == 0) ? ((long)WordsOf(mesh: mesh)) : 0L);

        foreach (var chunk in mesh.Chunks) { words += WordsOf(mesh: chunk); }

        return (words * sizeof(uint));
    }
    /// <summary>The index section's words: all levelled triangles' indices, then one three-word row per level, including
    /// zero, holding its first triangle, vertex count and error, then the clusters' table (<see cref="SdfMeshClusters"/>),
    /// whose header alone, a zero cluster count, stands for a mesh drawn whole.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns>Its index words.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static int IndexWordsOf(SdfMesh mesh) {
        ArgumentNullException.ThrowIfNull(mesh);

        return checked((((3 * mesh.LevelledTriangleCount) + (3 * (mesh.Levels.Count + 1))) + (mesh.Clusters?.TableWords ?? SdfMeshClusters.HeaderWords)));
    }
    /// <summary>The triangle-material words a mesh takes: one a triangle of every level, laid out as its indices are, or
    /// none for a mesh without them.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns>Its triangle-material words.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static int MaterialWordsOf(SdfMesh mesh) {
        ArgumentNullException.ThrowIfNull(mesh);

        return (mesh.HasTriangleMaterials ? mesh.LevelledTriangleCount : 0);
    }
    /// <summary>The words a mesh's members take: none for a mesh without them, otherwise their count, each member's
    /// <see cref="SdfMeshRecord.MemberWords"/> words and SkinVertexWords per vertex.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns>Its members' words.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static int SkinWordsOf(SdfMesh mesh) {
        ArgumentNullException.ThrowIfNull(mesh);

        return (mesh.VertexMembers.IsEmpty ? 0 : checked(((1 + (mesh.Members.Length * SdfMeshRecord.MemberWords)) + (SdfMeshRecord.SkinVertexWords * mesh.VertexMembers.Length))));
    }
    /// <summary>Writes a list of draws that each hold their own look into the region's words as
    /// <paramref name="layout"/> places them, and each draw's own entry into <paramref name="entries"/>: draw <c>i</c>
    /// names entry <c>i</c>, which shows its mesh at generation one.</summary>
    /// <param name="draws">The draws <see cref="Plan"/> planned.</param>
    /// <param name="meshes">The placements <see cref="Plan"/> wrote for the same draws.</param>
    /// <param name="layout">The layout <see cref="Plan"/> returned for the same draws.</param>
    /// <param name="generations">Each staged index's explicit nonzero history generation.</param>
    /// <param name="destination">The region's words; at least <see cref="SdfMeshRegionLayout.Words"/> of them, and only
    /// those are written.</param>
    /// <param name="entries">The entries' words; at least <see cref="SdfMeshRecord.EntryWords"/> a draw.</param>
    /// <exception cref="ArgumentNullException"><paramref name="draws"/> or <paramref name="meshes"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than the layout, or
    /// <paramref name="entries"/> shorter than the entries.</exception>
    public static void Write(IReadOnlyList<SdfMeshDraw> draws, Dictionary<SdfMesh, SdfMeshRegionMesh> meshes, SdfMeshRegionLayout layout, ReadOnlySpan<uint> generations, Span<uint> destination, Span<uint> entries) {
        RequireDestination(destination: destination, layout: layout);
        WriteDraws(
            destination: destination,
            draws: draws,
            generations: generations
        );
        WriteEntries(
            destination: entries,
            draws: draws,
            meshes: meshes
        );
        WriteMeshes(
            destination: destination,
            layout: layout,
            meshes: meshes
        );
    }
    /// <summary>Writes only the draw records of a list of draws that each hold their own look, the region's first
    /// <see cref="SdfMeshRecord.DrawWords"/> words a draw, as <see cref="Write"/> writes them: draw <c>i</c> names entry
    /// <c>i</c>.</summary>
    /// <param name="draws">The draws.</param>
    /// <param name="generations">Each staged index's explicit nonzero history generation.</param>
    /// <param name="destination">The draw records' words; at least <see cref="SdfMeshRecord.DrawWords"/> a draw.</param>
    /// <exception cref="ArgumentNullException"><paramref name="draws"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than the records.</exception>
    public static void WriteDraws(IReadOnlyList<SdfMeshDraw> draws, ReadOnlySpan<uint> generations, Span<uint> destination) {
        ArgumentNullException.ThrowIfNull(draws);
        if (generations.Length != draws.Count) { throw new ArgumentException(message: "Every draw needs its explicitly observed generation.", paramName: nameof(generations)); }
        if (destination.Length < (draws.Count * SdfMeshRecord.DrawWords)) {
            throw new ArgumentException(message: $"{draws.Count} draw records need {(draws.Count * SdfMeshRecord.DrawWords)} words; the destination holds {destination.Length}.", paramName: nameof(destination));
        }

        for (var draw = 0; (draw < draws.Count); draw++) {
            var item = draws[draw];

            WriteRecord(draw: item.WithoutLook, entry: draw, generation: generations[draw], mesh: item.Mesh,
                record: destination.Slice(length: SdfMeshRecord.DrawWords, start: (draw * SdfMeshRecord.DrawWords)));
        }
    }
    /// <summary>Writes each draw's own look entry (<see cref="SdfMeshDraw.OwnLook"/>) at its index, showing its mesh at
    /// generation one, as <see cref="Write"/> writes them.</summary>
    /// <param name="draws">The draws.</param>
    /// <param name="meshes">The placements of every mesh the draws name.</param>
    /// <param name="destination">The entries' words; at least <see cref="SdfMeshRecord.EntryWords"/> a draw.</param>
    /// <exception cref="ArgumentNullException"><paramref name="draws"/> or <paramref name="meshes"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than the entries.</exception>
    /// <exception cref="KeyNotFoundException">A draw names a mesh <paramref name="meshes"/> does not place.</exception>
    public static void WriteEntries(IReadOnlyList<SdfMeshDraw> draws, Dictionary<SdfMesh, SdfMeshRegionMesh> meshes, Span<uint> destination) {
        ArgumentNullException.ThrowIfNull(draws);
        ArgumentNullException.ThrowIfNull(meshes);
        if (destination.Length < (draws.Count * SdfMeshRecord.EntryWords)) {
            throw new ArgumentException(message: $"{draws.Count} entries need {(draws.Count * SdfMeshRecord.EntryWords)} words; the destination holds {destination.Length}.", paramName: nameof(destination));
        }
        for (var draw = 0; (draw < draws.Count); draw++) {
            var item = draws[draw];

            WriteEntry(entry: item.OwnLook, generation: 1u, placement: meshes[item.Mesh], stands: true,
                words: destination.Slice(length: SdfMeshRecord.EntryWords, start: (draw * SdfMeshRecord.EntryWords)));
        }
    }
    // The pose words (SdfMeshRecord.PoseWords): a draw riding its slot's scale and zeros, or any other's affine rows (the
    // basis rows, then the translation; the matrix's fourth column is the affine 0, 0, 0, 1 and is not kept).
    private static void WritePoseWords(in Matrix4x4 matrix, float scale, bool rides, Span<uint> record) {
        record = record[..SdfMeshRecord.PoseWords];
        if (rides) {
            record.Clear();
            record[SdfMeshRecord.ScaleWord] = BitConverter.SingleToUInt32Bits(value: scale);

            return;
        }
        record[0] = BitConverter.SingleToUInt32Bits(value: matrix.M11);
        record[1] = BitConverter.SingleToUInt32Bits(value: matrix.M12);
        record[2] = BitConverter.SingleToUInt32Bits(value: matrix.M13);
        record[3] = BitConverter.SingleToUInt32Bits(value: matrix.M21);
        record[4] = BitConverter.SingleToUInt32Bits(value: matrix.M22);
        record[5] = BitConverter.SingleToUInt32Bits(value: matrix.M23);
        record[6] = BitConverter.SingleToUInt32Bits(value: matrix.M31);
        record[7] = BitConverter.SingleToUInt32Bits(value: matrix.M32);
        record[8] = BitConverter.SingleToUInt32Bits(value: matrix.M33);
        record[9] = BitConverter.SingleToUInt32Bits(value: matrix.M41);
        record[10] = BitConverter.SingleToUInt32Bits(value: matrix.M42);
        record[11] = BitConverter.SingleToUInt32Bits(value: matrix.M43);
    }
    /// <summary>Writes only the meshes a list of draws names, every word past the draw records, as <see cref="Write"/>
    /// writes them.</summary>
    /// <param name="meshes">The placements <see cref="Plan"/> wrote.</param>
    /// <param name="layout">The layout <see cref="Plan"/> returned for the same draws.</param>
    /// <param name="destination">The region's words; at least <see cref="SdfMeshRegionLayout.Words"/> of them.</param>
    /// <exception cref="ArgumentNullException"><paramref name="meshes"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than the layout.</exception>
    public static void WriteMeshes(Dictionary<SdfMesh, SdfMeshRegionMesh> meshes, SdfMeshRegionLayout layout, Span<uint> destination) {
        ArgumentNullException.ThrowIfNull(meshes);
        RequireDestination(destination: destination, layout: layout);

        foreach (var (mesh, placement) in meshes) {
            using var held = mesh.Hold();

            WriteMesh(
                destination: destination,
                held: in held,
                placement: placement
            );
        }
    }
    /// <summary>Writes one mesh's vertices, triangle materials and indices at the words its placement names.</summary>
    /// <param name="held">The mesh, held so its normals and coarser levels' indices are resident while they are read
    /// (<see cref="SdfMesh.Held"/>).</param>
    /// <param name="placement">Where the mesh's sections lie, in words from the start of
    /// <paramref name="destination"/>.</param>
    /// <param name="destination">The words the placement counts from.</param>
    /// <exception cref="ArgumentNullException">The hold names no mesh.</exception>
    /// <exception cref="ArgumentException">A level or cluster would use a reserved indirect draw segment.</exception>
    public static void WriteMesh(in SdfMesh.Held held, SdfMeshRegionMesh placement, Span<uint> destination) {
        var mesh = held.Mesh;

        ArgumentNullException.ThrowIfNull(argument: mesh, paramName: nameof(held));

        // The highest identity bit names an instanced command. The last segment below it is SdfMeshRelativeGlass.
        const int RelativeGlass = ((1 << (31 - SdfKernelInterfaces.MeshLevelShift)) - 1);
        var last = mesh.Levels.Count + (mesh.Clusters is { } partition ? partition.Count * partition.Levels : 0);
        if (last >= RelativeGlass) {
            throw new ArgumentException(message: "The mesh's levels and clusters exceed the indirect draw identity.", paramName: nameof(held));
        }

        var positions = held.Positions.Span;
        var normals = held.Normals.Span;
        var grid = mesh.VertexGrid;
        var section = destination[placement.VertexWord..];

        grid.WriteHeader(words: section);
        section = section[SdfMeshVertexGrid.HeaderWords..];
        for (var vertex = 0; (vertex < positions.Length); vertex++) {
            grid.WriteVertex(
                normal: (normals.IsEmpty ? 0u : SdfMeshVertexGrid.NormalCode(normal: normals[vertex])),
                position: positions[vertex],
                words: section.Slice(length: SdfMeshRecord.VertexWords, start: (vertex * SdfMeshRecord.VertexWords))
            );
        }

        var materialWord = placement.MaterialWord;
        var indexWord = placement.IndexWord;

        for (var level = 0; (level <= mesh.Levels.Count); level++) {
            var levelMaterials = held.LevelMaterials(level: level).Span;
            var levelIndices = held.LevelIndices(level: level).Span;

            levelMaterials.CopyTo(destination: destination[materialWord..]);
            levelIndices.CopyTo(destination: destination[indexWord..]);
            materialWord += levelMaterials.Length;
            indexWord += levelIndices.Length;
        }
        // A shared table after this mesh's indices, independent of draw count, then the clusters' table.
        var firstTriangle = 0;
        Span<int> levelFirst = stackalloc int[SdfMeshClusters.MostLevels];

        for (var level = 0; (level <= mesh.Levels.Count); level++) {
            var triangles = ((level == 0) ? mesh.TriangleCount : mesh.Levels[(level - 1)].TriangleCount);

            if (level < levelFirst.Length) { levelFirst[level] = firstTriangle; }
            destination[indexWord++] = ((uint)firstTriangle);
            destination[indexWord++] = ((uint)(3 * triangles));
            destination[indexWord++] = BitConverter.SingleToUInt32Bits(value: ((level == 0) ? 0f : mesh.Levels[(level - 1)].Error));
            firstTriangle += triangles;
        }
        if (mesh.Clusters is { } clusters) {
            clusters.Write(destination: destination.Slice(start: indexWord, length: clusters.TableWords), levelFirst: levelFirst);
            indexWord += clusters.TableWords;
        } else {
            destination[indexWord++] = 0u;
            destination[indexWord++] = 0u;
        }
        if (mesh.VertexMembers.IsEmpty) { return; }

        var members = mesh.Members.Span;
        var skin = destination[placement.SkinWord..];

        skin[0] = ((uint)members.Length);
        for (var member = 0; (member < members.Length); member++) {
            var words = skin.Slice(length: SdfMeshRecord.MemberWords, start: (1 + (member * SdfMeshRecord.MemberWords)));

            var (offset, position, orientation) = members[member];

            words[0] = unchecked((uint)offset);
            words[1] = BitConverter.SingleToUInt32Bits(value: position.X);
            words[2] = BitConverter.SingleToUInt32Bits(value: position.Y);
            words[3] = BitConverter.SingleToUInt32Bits(value: position.Z);
            words[4] = BitConverter.SingleToUInt32Bits(value: orientation.X);
            words[5] = BitConverter.SingleToUInt32Bits(value: orientation.Y);
            words[6] = BitConverter.SingleToUInt32Bits(value: orientation.Z);
            words[7] = BitConverter.SingleToUInt32Bits(value: orientation.W);
        }

        var vertexMembers = mesh.VertexMembers.Span;
        var perVertex = skin[(1 + (members.Length * SdfMeshRecord.MemberWords))..];

        for (var vertex = 0; (vertex < vertexMembers.Length); vertex++) {
            var influence = (mesh.Influences.IsEmpty ? SdfMeshInfluence.Rigid : mesh.Influences.Span[vertex]);

            perVertex[(SdfMeshRecord.SkinVertexWords * vertex)] = vertexMembers[vertex];
            perVertex[((SdfMeshRecord.SkinVertexWords * vertex) + 1)] = influence.Blend;
            perVertex[((SdfMeshRecord.SkinVertexWords * vertex) + 2)] = influence.GradientXY;
            perVertex[((SdfMeshRecord.SkinVertexWords * vertex) + 3)] = influence.GradientZ;
        }
    }

    private static void RequireDestination(Span<uint> destination, SdfMeshRegionLayout layout) {
        if (destination.Length < layout.Words) {
            throw new ArgumentException(
                message: $"The mesh region needs {layout.Words} words; the destination holds {destination.Length}.",
                paramName: nameof(destination)
            );
        }
    }
}
/// <summary>Where one distinct mesh sits in the mesh region, in the words a draw's record names it by, counted from the
/// region's start.</summary>
/// <param name="VertexWord">The word the mesh's vertex section starts at: its grid's header, then its vertices.</param>
/// <param name="MaterialWord">The word the mesh's first triangle material sits at.</param>
/// <param name="IndexWord">The word the mesh's first index sits at.</param>
/// <param name="IndexCount">The mesh's index count.</param>
/// <param name="SkinWord">The word the mesh's members start at, or zero for a mesh without them.</param>
public readonly record struct SdfMeshRegionMesh(int VertexWord, int MaterialWord, int IndexWord, int IndexCount, int SkinWord = 0);
/// <summary>The sections of one mesh region (<see cref="SdfMeshRegion"/>), in words from the region's start.</summary>
/// <param name="DrawCount">The draw records, from word zero.</param>
/// <param name="VertexWords">The meshes' vertex sections' words (<see cref="SdfMeshRegion.VertexWordsOf"/>), from
/// <see cref="VertexWordOffset"/>.</param>
/// <param name="MaterialCount">The triangle materials, one word each, from <see cref="MaterialWordOffset"/>.</param>
/// <param name="IndexCount">The indices, one word each, from <see cref="IndexWordOffset"/>.</param>
/// <param name="SkinCount">The meshes' members' words (<see cref="SdfMeshRegion.SkinWordsOf"/>), from
/// <see cref="SkinWordOffset"/>.</param>
public readonly record struct SdfMeshRegionLayout(int DrawCount, int VertexWords, int MaterialCount, int IndexCount, int SkinCount = 0) {
    /// <summary>Gets the region's size in bytes.</summary>
    public ulong Bytes => (((ulong)Words) * sizeof(uint));
    /// <summary>Gets the word the index section starts at.</summary>
    public int IndexWordOffset => (MaterialWordOffset + MaterialCount);
    /// <summary>Gets the word the triangle-material section starts at, past the vertices.</summary>
    public int MaterialWordOffset => (VertexWordOffset + VertexWords);
    /// <summary>Gets the word the vertex section starts at, past the draw records.</summary>
    public int VertexWordOffset => (DrawCount * SdfMeshRecord.DrawWords);
    /// <summary>Gets the word the members section starts at, past the indices.</summary>
    public int SkinWordOffset => (IndexWordOffset + IndexCount);
    /// <summary>Gets the region's size in words.</summary>
    public int Words => (SkinWordOffset + SkinCount);
}
