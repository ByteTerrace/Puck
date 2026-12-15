using System.Numerics;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Jobs;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;

namespace Puck.SdfVm;

/// <summary>The thresholds a mesh audit (<see cref="SdfMeshAudit"/>) flags a sample past and how it groups them.</summary>
public sealed record SdfMeshAuditOptions {
    /// <summary>Gets the rendered mesh level to measure, zero for the merged surface. Each chunk uses its last
    /// available level when it has fewer levels. Thresholds retain the merged surface's cell.</summary>
    public int Level { get; init; }
    /// <summary>Gets the distance off the field's surface, in the mesh's cells, past which a vertex, triangle centroid or
    /// edge midpoint is flagged.</summary>
    public float ErrorCells { get; init; } = 0.25f;
    /// <summary>Gets the angle, in degrees, between a triangle's normal and the field's gradient past which the triangle
    /// is flagged.</summary>
    public float NormalDegrees { get; init; } = 30f;
    /// <summary>Gets the angle, in degrees, between a smooth vertex's shading normal and the field's gradient at the
    /// vertex past which the vertex is flagged rough.</summary>
    public float RoughDegrees { get; init; } = 10f;
    /// <summary>Gets the probe step, in the mesh's cells, of the field gradient a smooth vertex's shading normal is
    /// measured against: wide enough that relief under the cell averages out, narrow enough that the surface's own
    /// curvature does not.</summary>
    public float RoughCells { get; init; } = 0.25f;
    /// <summary>Gets the samples along the longest axis of the lattice the field's zero set is found on.</summary>
    public int MissingSamples { get; init; } = 48;
    /// <summary>Optional finite group envelope in the mesh's frame before the bake narrows it.</summary>
    public (Vector3 Low, Vector3 High)? AuthoredBounds { get; init; }
    /// <summary>Gets the most clusters a report keeps, worst first.</summary>
    public int Clusters { get; init; } = 5;
    /// <summary>Gets the shapes a cluster names, nearest first.</summary>
    public int Shapes { get; init; } = 3;
    /// <summary>Gets the widest probe step, in metres, of the field gradient a triangle's normal is measured against: a
    /// mesh whose cell is finer probes at an eighth of its cell, no finer than the evaluator resolves
    /// (<see cref="SdfMeshCpuField.ResolutionSpacing"/>).</summary>
    public float GradientStep { get; init; } = 0.001f;
    /// <summary>Gets the length of the field's gradient at a triangle's centroid below which the field there is a loose
    /// bound rather than a distance: the bake's lattice reads values the contour cannot place a surface from, such as a
    /// stretched ellipsoid's or a non-uniform scale's lower bound. A distance's gradient has length one; a smooth blend's
    /// dips toward cos(θ/2) at a crease of angle θ.</summary>
    public float LooseSlope { get; init; } = 0.6f;
}
/// <summary>One metric of an audited mesh over its samples: how many, its median, 99th percentile and largest value,
/// and how many samples passed its threshold.</summary>
/// <param name="Count">The samples measured.</param>
/// <param name="P50">The median, in the metric's unit.</param>
/// <param name="P99">The 99th percentile.</param>
/// <param name="Max">The largest value.</param>
/// <param name="Over">The samples past the metric's threshold.</param>
public readonly record struct SdfMeshAuditStatistic(int Count, float P50, float P99, float Max, int Over);
/// <summary>A shape of an audited group and its own distance from a cluster's center, in metres: negative inside it.</summary>
/// <param name="Name">The shape's name.</param>
/// <param name="Distance">The shape's own field at the cluster's center.</param>
public readonly record struct SdfMeshAuditShape(string Name, float Distance);
/// <summary>A shape of an audited group and how many of a mesh's samples its own surface lies nearest.</summary>
/// <param name="Name">The shape's name.</param>
/// <param name="Count">The samples.</param>
public readonly record struct SdfMeshAuditShapeCount(string Name, int Count);
/// <summary>A cluster of a mesh's flagged samples: where it lies in the group's frame, how far it spans, how bad it is and
/// which shapes' surfaces lie nearest it.</summary>
/// <param name="Center">The mean of its samples, in the group's frame.</param>
/// <param name="Extent">The size of the box its samples span, in metres.</param>
/// <param name="Score">The sum of its samples' severities: each a distance off the surface in cells, a normal's error
/// over a right angle, or one for a fold.</param>
/// <param name="Samples">The flagged samples it holds.</param>
/// <param name="Off">The vertices, centroids and midpoints off the surface among them.</param>
/// <param name="Turned">The triangles whose normals stray from the gradient among them.</param>
/// <param name="Shaded">The triangles whose corners' shading normals stray from the gradient among them.</param>
/// <param name="Folded">The folded edges among them.</param>
/// <param name="Missing">The surface points no triangle covers among them.</param>
/// <param name="WorstError">The largest distance off the surface among them, in metres.</param>
/// <param name="WorstNormal">The largest normal error among them, in degrees.</param>
/// <param name="Shapes">The shapes whose own surfaces lie nearest its center, nearest first.</param>
public sealed record SdfMeshAuditCluster(Vector3 Center, Vector3 Extent, float Score, int Samples, int Off, int Turned, int Shaded, int Folded, int Missing, float WorstError, float WorstNormal, IReadOnlyList<SdfMeshAuditShape> Shapes) {
    /// <summary>Gets the smooth vertices whose shading normals stray from the gradient across a fraction of a cell among
    /// them (<see cref="SdfMeshAuditReport.RoughError"/>).</summary>
    public int Rough { get; init; }
    /// <summary>Gets the position of its most severe sample, in the group's frame.</summary>
    public Vector3 Worst { get; init; }
    /// <summary>Gets the unit direction the mesh faces at its most severe sample (the wound face normal of a turned
    /// triangle, the straying corner's shading normal of a shaded one); zero for a sample with no facing.</summary>
    public Vector3 WorstFacing { get; init; }
    /// <summary>Gets the field's unit gradient at its most severe sample; zero where the field is flat.</summary>
    public Vector3 WorstGradient { get; init; }

    /// <summary>Gets the unit direction its samples spread along most: the line an edge defect runs along.</summary>
    public Vector3 Axis { get; init; } = Vector3.UnitX;
    /// <summary>Gets positions of up to sixteen of its samples, spread over them, at which its shapes are named.</summary>
    public IReadOnlyList<Vector3> Probes { get; init; } = [];
}
/// <summary>A baked mesh measured against the field it was baked from (<see cref="SdfMeshAudit.Audit"/>).</summary>
/// <param name="Triangles">The mesh's triangles.</param>
/// <param name="Vertices">The mesh's vertices.</param>
/// <param name="Cell">The mesh's cell, in metres: the median length of its edges, the spacing its contour placed one
/// vertex a cell at.</param>
/// <param name="VertexError">The field's magnitude at each vertex, in metres.</param>
/// <param name="CentroidError">The field's magnitude at each triangle's centroid, in metres.</param>
/// <param name="MidpointError">The field's magnitude at each edge's midpoint, in metres.</param>
/// <param name="NormalError">The angle between each triangle's normal and the field's gradient at its centroid, in
/// degrees.</param>
/// <param name="ShadingError">The largest angle between a triangle's corners' shading normals and the field's gradient at
/// its centroid, in degrees: what the normals debug view draws.</param>
/// <param name="RoughError">The angle between each smooth vertex's shading normal and the field's gradient at the vertex
/// across <see cref="SdfMeshAuditOptions.RoughCells"/> of a cell, in degrees: relief under the mesh's cell that the
/// surface the field describes at that scale does not have, which shading shows as mottling.</param>
/// <param name="SlopeDeficit">How far the length of the field's gradient at each triangle's centroid falls short of a
/// distance's one: past one less <see cref="SdfMeshAuditOptions.LooseSlope"/>, the field there is a loose bound.</param>
/// <param name="LooseShapes">The shapes that make the field loose over its triangles, with how many triangles each,
/// most first: at each loose centroid, the loosest own field among the shapes whose surfaces lie within two cells.</param>
/// <param name="Folds">The edges whose two triangles turn by more than 120 degrees, other than on the field's own creases
/// (<see cref="SdfMeshAuditReport.CreaseFolds"/>).</param>
/// <param name="Flipped">The triangles whose normals face against the field's gradient.</param>
/// <param name="Slivers">The triangles narrower than a twentieth of their longest edge.</param>
/// <param name="OpenEdges">The edges one triangle alone holds.</param>
/// <param name="NonManifoldEdges">The edges more than two triangles hold.</param>
/// <param name="Crossings">The points of the field's zero set the audit found on its lattice.</param>
/// <param name="MissingCrossings">The crossings farther than a cell from every triangle.</param>
/// <param name="ClosedCrossings">The crossings covered only by the air surfaces the bake discarded.</param>
/// <param name="Clusters">The worst clusters of flagged samples, worst first.</param>
/// <param name="Score">The sum of every flagged sample's severity.</param>
public sealed record SdfMeshAuditReport(
    int Triangles,
    int Vertices,
    float Cell,
    SdfMeshAuditStatistic VertexError,
    SdfMeshAuditStatistic CentroidError,
    SdfMeshAuditStatistic MidpointError,
    SdfMeshAuditStatistic NormalError,
    SdfMeshAuditStatistic ShadingError,
    SdfMeshAuditStatistic RoughError,
    SdfMeshAuditStatistic SlopeDeficit,
    IReadOnlyList<SdfMeshAuditShapeCount> LooseShapes,
    int Folds,
    int Flipped,
    int Slivers,
    int OpenEdges,
    int NonManifoldEdges,
    int Crossings,
    int MissingCrossings,
    int ClosedCrossings,
    IReadOnlyList<SdfMeshAuditCluster> Clusters,
    float Score
) {
    /// <summary>Gets the flipped triangles, folds, off-surface vertices, open edges and missing crossings sorted into
    /// <see cref="SdfMeshDefectClass"/>es, each class with what the refinement did with the cells its items lie in; one
    /// entry per class, in the enum's order.</summary>
    public IReadOnlyList<SdfMeshDefectTally> Defects { get; init; } = [];
    /// <summary>Gets the edges whose two triangles turn by more than 120 degrees where each faces the field's gradient at
    /// its own centroid within <see cref="SdfMeshAuditOptions.NormalDegrees"/>: the field's own sharp creases, which
    /// <see cref="Folds"/> leaves out.</summary>
    public int CreaseFolds { get; init; }
    /// <summary>Farthest uncovered field crossing beyond the mesh's bounding box, in metres.
    /// This lower bound on deviation remains meaningful for a whole missing component.</summary>
    public float MissingExtent { get; init; }
}
/// <summary>The classes a mesh's geometric defects are sorted into. The sort reads the mesh and the field alone (an
/// item's height against the mesh's cell), so a class is a reading of the geometry, not a record of the bake's cause.</summary>
public enum SdfMeshDefectClass {
    /// <summary>A vertex off the field's surface past the audit's error threshold, as its crossings' tangent planes put it
    /// at a crease the field check does not move.</summary>
    OffSurfaceVertex,
    /// <summary>A flipped triangle or a fold whose smallest height is under a tenth of the cell: a strip between two rows
    /// of vertices a few hundredths of a cell apart along a crease.</summary>
    CreaseSliver,
    /// <summary>A flipped triangle or a fold whose smallest height is under a whole cell and not a sliver: a face narrower
    /// than the cell between two creases.</summary>
    NarrowFace,
    /// <summary>A crossing of the field's zero set no triangle lies within a cell of: a tip or sheet thinner than the
    /// cell that stops short or is lost.</summary>
    ShortTip,
    /// <summary>A flipped triangle or fold a cell high or more, and every open or non-manifold edge.</summary>
    Other,
}
/// <summary>One class of a mesh's defects and where the bake's refinement stood at each item (<see cref="SdfRefinementMap"/>).</summary>
/// <param name="Class">The class.</param>
/// <param name="Count">The items in it.</param>
/// <param name="NotScanned">The items whose lattice the bake never ran the refinement scan on (<see cref="SdfCellFlag.NotScanned"/>).</param>
/// <param name="LatticeUnrefined">The items whose lattice the scan ran on and left whole (<see cref="SdfCellFlag.LatticeUnrefined"/>).</param>
/// <param name="Unflagged">The items in a cell the refinement did not flag and that touched no flagged cell
/// (<see cref="SdfCellFlag.Unflagged"/>).</param>
/// <param name="Ring">The items in a cell that contoured fine from interpolated coarse values beside a flagged cell
/// (<see cref="SdfCellFlag.Ring"/>).</param>
/// <param name="Measured">The items in a cell the refinement flagged and measured at the fine spacing
/// (<see cref="SdfCellFlag.Measured"/>).</param>
/// <param name="Unknown">The items with no flag: the mesh was stored, so no map exists, or the item lies outside the
/// lattice.</param>
public sealed record SdfMeshDefectTally(SdfMeshDefectClass Class, int Count, int NotScanned, int LatticeUnrefined, int Unflagged, int Ring, int Measured, int Unknown) {
    /// <summary>Gets the items in a cell a sheet or gap thinner than a cell crosses an edge of.</summary>
    public int Thin { get; init; }
}
/// <summary>
/// Measures a baked mesh against the field it was baked from: how far its vertices, centroids and edge midpoints lie off
/// the field's surface, how far its triangles' normals stray from the field's gradient, where its triangles fold, flip,
/// thin to slivers or leave edges open, and where the field's zero set has no triangle near it. It reads a group's field
/// on the CPU through <see cref="SdfFieldEvaluator"/> (<see cref="Field"/>, the instances the bake sampled posed as it
/// posed them), and names each cluster of flagged samples by the shapes whose own fields (<see cref="ShapeFields"/>) lie
/// nearest it, so a bake defect is found, located and attributed without looking at a frame.
/// <para>Presentation alone: the audit reads stored meshes and evaluates fields, and its report is a pure function of
/// the mesh, the fields and the options, so a later run over the same inputs prints the same report.</para>
/// </summary>
public static class SdfMeshAudit {
    // The fewest items a run of the audit's parallel loops holds: each item is a few field evaluations, so a run of these
    // pays for its partition.
    private const int AuditRun = 32;

    // Runs `body` for every index below `count`, in contiguous runs of at least `least` that fork on the job pool whose
    // worker asks, at that work's class, or across the runtime's pool for a tool's thread (PoolFork). Each index writes only
    // its own slot, so the result is the same however the runs fall.
    private static void ForEach(int count, int least, Action<int> body) => _ = PoolFork.RunRanges(count: count, idle: null, least: least, body: (_, start, end) => {
        for (var index = start; (index < end); index++) { body(obj: index); }
    });
    /// <summary>Returns the surface a forced level draws, with only its referenced vertices: level zero names none of
    /// the vertices the coarser levels made (<see cref="SdfMeshCollapse"/>). Chunk boundaries keep their coincident
    /// positions, which the audit welds before measuring topology.</summary>
    /// <param name="mesh">The stored mesh.</param>
    /// <param name="level">The requested level, zero for the merged surface; clamped per piece to its last level.</param>
    /// <returns>The selected surface.</returns>
    public static SdfMesh Surface(SdfMesh mesh, int level) {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        if (mesh.Chunks.Count > 0) {
            return SdfMeshChunks.Join(chunks: mesh.Chunks.Select(selector: chunk => Surface(level: level, mesh: chunk)).ToArray());
        }
        if (mesh.Levels.Count == 0) { return mesh; }
        var selected = Math.Min(val1: level, val2: mesh.Levels.Count);
        using var held = mesh.Hold();

        return Subset(indices: held.LevelIndices(level: selected).Span, materials: held.LevelMaterials(level: selected).ToArray(), mesh: mesh, sources: out _);
    }
    /// <summary>Returns the triangles an index list names over a mesh's vertices as a mesh of their own, holding only the
    /// vertices they reference, with their normals and members, and the mesh's members, cell and enclosure.</summary>
    /// <param name="mesh">The mesh whose vertices <paramref name="indices"/> names.</param>
    /// <param name="indices">Three of the mesh's vertex indices per triangle, at least one triangle.</param>
    /// <param name="materials">One palette entry per triangle of <paramref name="indices"/>, or none.</param>
    /// <param name="sources">Each kept vertex's index in <paramref name="mesh"/>.</param>
    /// <returns>The subset mesh.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static SdfMesh Subset(SdfMesh mesh, ReadOnlySpan<uint> indices, ReadOnlyMemory<uint> materials, out int[] sources) {
        ArgumentNullException.ThrowIfNull(argument: mesh);

        using var held = mesh.Hold();
        var compact = new uint[indices.Length];
        var kept = new int[Math.Min(val1: indices.Length, val2: mesh.VertexCount)];
        var count = SdfMesh.CompactVertices(compacted: compact, indices: indices, remap: new int[mesh.VertexCount], sources: kept);

        sources = kept.AsSpan(start: 0, length: count).ToArray();

        static T[] Gather<T>(ReadOnlySpan<T> plane, int[] at) {
            if (plane.IsEmpty) { return []; }

            var gathered = new T[at.Length];

            for (var index = 0; (index < at.Length); index++) { gathered[index] = plane[at[index]]; }
            return gathered;
        }
        return new SdfMesh(positions: Gather(at: sources, plane: held.Positions.Span), indices: compact, normals: Gather(at: sources, plane: held.Normals.Span), triangleMaterials: materials,
            members: mesh.Members, vertexMembers: Gather(at: sources, plane: mesh.VertexMembers.Span), influences: Gather(at: sources, plane: mesh.Influences.Span)) { BakeCell = mesh.BakeCell, Encloses = mesh.Encloses };
    }
    /// <summary>Returns a triangle's unit face normal by its winding, or zero for a degenerate triangle (a height under a
    /// five-hundredth of its longest edge), whose corners are collinear to rounding and whose facing is noise.</summary>
    /// <param name="a">The first corner.</param>
    /// <param name="b">The second corner.</param>
    /// <param name="c">The third corner.</param>
    /// <returns>The face normal, or zero.</returns>
    public static Vector3 FaceNormal(Vector3 a, Vector3 b, Vector3 c) {
        var cross = Vector3.Cross(vector1: (b - a), vector2: (c - a));
        var longest = MathF.Max(x: Vector3.DistanceSquared(value1: a, value2: b), y: MathF.Max(x: Vector3.DistanceSquared(value1: b, value2: c), y: Vector3.DistanceSquared(value1: c, value2: a)));

        return ((((longest <= 0f) ? 0f : (cross.Length() / longest)) >= DegenerateRatio) ? Vector3.Normalize(value: cross) : Vector3.Zero);
    }
    /// <summary>Returns the way most of a mesh's triangles wind against a field: one where most face along its gradient,
    /// minus one where most face against it.</summary>
    /// <param name="faceNormals">Each triangle's face normal (<see cref="FaceNormal"/>).</param>
    /// <param name="gradients">The field's unit gradient at each triangle's centroid, or zero where it is flat.</param>
    /// <returns>The winding a triangle is judged against (<see cref="Flips"/>).</returns>
    public static float Winding(ReadOnlySpan<Vector3> faceNormals, ReadOnlySpan<Vector3> gradients) {
        var agree = 0L;

        for (var triangle = 0; (triangle < faceNormals.Length); triangle++) {
            agree += Math.Sign(value: Vector3.Dot(vector1: faceNormals[triangle], vector2: gradients[triangle]));
        }

        return ((agree < 0) ? -1f : 1f);
    }
    /// <summary>Returns whether a triangle faces against the field's gradient at its centroid, judged against the way
    /// its mesh winds: the audit's flipped triangle. A degenerate triangle or a flat field judges nothing.</summary>
    /// <param name="faceNormal">The triangle's face normal (<see cref="FaceNormal"/>).</param>
    /// <param name="gradient">The field's unit gradient at its centroid.</param>
    /// <param name="winding">The mesh's winding (<see cref="Winding"/>).</param>
    /// <returns><see langword="true"/> when the triangle is flipped.</returns>
    public static bool Flips(Vector3 faceNormal, Vector3 gradient, float winding) =>
        ((faceNormal != Vector3.Zero) && (gradient != Vector3.Zero) && (Vector3.Dot(vector1: (winding * faceNormal), vector2: gradient) < 0f));

    // A crossing's position is refined by this many halvings of its lattice edge.
    private const int Bisections = 10;
    // Two triangles sharing an edge fold when their normals' dot product falls below this: a turn past 120 degrees.
    private const float FoldDot = -0.5f;
    // The probe step of a triangle's facing gradient, in the mesh's cells, at most SdfMeshAuditOptions.GradientStep.
    private const float GradientCells = 0.125f;
    // A triangle is a sliver when twice its area over its longest edge squared falls below this: a height under a
    // twentieth of that edge.
    // A flipped triangle or a fold whose smallest height is under this share of the mesh's cell lies between two rows of
    // vertices a few hundredths of a cell apart along a crease; under a whole cell, it lies on a face narrower than the cell.
    private const float CreaseSliverHeight = 0.1f;
    private const float NarrowFaceHeight = 1f;
    // A triangle is degenerate when that ratio falls below this, a height under a five-hundredth of its longest edge:
    // its corners are collinear to rounding, so it draws nothing and its facing is noise, judged neither against the
    // gradient nor against its neighbours across an edge.
    private const float DegenerateRatio = 0.002f;
    // The samples of a cluster its shapes are named at.
    private const int ProbeCount = 16;
    // Two copies of a welded vertex carry one normal when their normals' dot product reaches this, within a degree.
    private const float CopyAgreement = 0.99985f;
    // The narrowest step, in metres, of the gradient a smooth vertex is measured against: sixteen raws of the evaluator's
    // 2^-16 m, so a raw of rounding on either side turns the gradient by under two degrees on a field of unit slope.
    private const float RoughStepFloor = 0.000244140625f;

    // The root mode the bake and audit sample a group's field under: detail shapes included and no instance culling.
    private const SdfFieldRootMode BakeRootMode = (SdfFieldRootMode.IncludeDetail | SdfFieldRootMode.Unculled);

    /// <summary>Returns the field a bake group samples, as an admitted-subtree projection: its instructions in order,
    /// each transform into a dynamic slot bound to the translation and rotation the group's geometry posed that slot at
    /// (<see cref="SdfMeshGeometryBuilder.Poses"/>), so the field lies in the group's own frame as its mesh does, and every
    /// detail shape kept, as the bake keeps it.</summary>
    /// <param name="program">The program the group was planned from.</param>
    /// <param name="group">The group.</param>
    /// <returns>The group's projected field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> or <paramref name="group"/> is
    /// <see langword="null"/>.</exception>
    /// <param name="poses">Optional current poses by slot offset for a posed skin audit, in the group's frame.</param>
    public static SdfFieldProjection Field(SdfProgram program, SdfMeshBakeGroup group, IReadOnlyDictionary<int, DynamicTransform>? poses = null) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: group);

        return program.Project(
            indices: group.InstructionIndices(program: program),
            poses: ResolvedPoses(group: group, poses: poses),
            rootMode: BakeRootMode,
            sampled: group.Geometry.Sampled
        );
    }
    // The posed field of a skin source's captured group projection (SdfMeshSkinSource).
    internal static SdfFieldProjection FieldOf(SdfFieldProjection projection, SdfMeshBakeGroup group, IReadOnlyDictionary<int, DynamicTransform>? poses) =>
        projection.Project(poses: ResolvedPoses(group: group, poses: poses), rootMode: BakeRootMode);
    /// <summary>Returns each shape of a bake group alone: for every shape instruction, the point transforms of its chain
    /// since the chain's reset, posed as <see cref="Field"/> poses them, then the shape as a union and the field edits that
    /// follow it, so its field is that shape's own surface in the group's frame.</summary>
    /// <param name="program">The program the group was planned from.</param>
    /// <param name="group">The group.</param>
    /// <returns>Each shape instruction's index in <paramref name="program"/> and its own projected field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> or <paramref name="group"/> is
    /// <see langword="null"/>.</exception>
    public static IReadOnlyList<(int Instruction, SdfFieldProjection Field)> ShapeFields(SdfProgram program, SdfMeshBakeGroup group) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: group);

        var indices = group.InstructionIndices(program: program);
        var instructions = program.Instructions;
        var shapes = new List<(int Instruction, SdfFieldProjection Field)>();
        var chain = new List<int>();

        for (var at = 0; (at < indices.Count); at++) {
            var index = indices[at];
            var op = instructions[index].Op;

            if (op == SdfOp.ResetPoint) {
                chain.Clear();
                chain.Add(item: index);
                continue;
            }
            if (op != SdfOp.ShapeBlend) {
                if (SdfOpRoles.Of(op: op) is SdfOpRole.Point or SdfOpRole.Lattice) { chain.Add(item: index); }
                continue;
            }

            var own = new List<int>(collection: chain) { index };

            for (var next = (at + 1); ((next < indices.Count) && (SdfOpRoles.Of(op: instructions[indices[next]].Op) == SdfOpRole.Field)); next++) {
                own.Add(item: indices[next]);
            }
            shapes.Add(item: (index, program.Project(
                indices: own,
                poses: group.Geometry.Poses,
                rootMode: BakeRootMode,
                sampled: group.Geometry.Sampled,
                unionShapes: new HashSet<int> { index }
            )));
        }

        return shapes;
    }
    /// <summary>Returns each slot's own part of a bake group whose shapes ride several dynamic slots: the group's field
    /// (<see cref="Field"/>) with every surface shape of another slot left out, each with the field edits that follow it,
    /// and the first shape left in each field scope blended as a union. A shape rides the slot its chain's last dynamic
    /// transform names since the chain's reset, or the group's own slot. Every carving shape
    /// (<see cref="SdfBoundAlgebra.Carves"/>) stays in every part at the pose the group's geometry keys its slot at, so a
    /// carve or clip one member makes in another stays cut where the part rests; where another member blended into it,
    /// the whole field differs.</summary>
    /// <param name="program">The program the group was planned from.</param>
    /// <param name="group">The group.</param>
    /// <returns>Each slot whose shapes the group holds and its part's projected field, the group's own slot first; a
    /// single entry for a group whose shapes all ride one slot.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> or <paramref name="group"/> is
    /// <see langword="null"/>.</exception>
    public static IReadOnlyList<(int Slot, SdfFieldProjection Field)> MemberFields(SdfProgram program, SdfMeshBakeGroup group) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: group);

        return MemberFieldsCore(
            group: group,
            indices: group.InstructionIndices(program: program),
            instructions: program.Instructions,
            project: (kept, first) => program.Project(indices: kept, poses: group.Geometry.Poses, rootMode: BakeRootMode, sampled: group.Geometry.Sampled, unionShapes: first)
        );
    }
    internal static IReadOnlyList<(int Slot, SdfFieldProjection Field)> MemberFieldsOf(SdfFieldProjection projection, SdfMeshBakeGroup group) =>
        MemberFieldsCore(
            group: group,
            indices: [.. Enumerable.Range(start: 0, count: projection.InstructionCount)],
            instructions: projection.Instructions,
            project: (kept, first) => projection.Project(indices: kept, poses: group.Geometry.Poses, rootMode: BakeRootMode, unionShapes: first)
        );
    private static IReadOnlyList<(int Slot, SdfFieldProjection Field)> MemberFieldsCore(
        SdfMeshBakeGroup group,
        IReadOnlyList<int> indices,
        IReadOnlyList<SdfInstruction> instructions,
        Func<IReadOnlyList<int>, IReadOnlySet<int>?, SdfFieldProjection> project
    ) {
        var slotOf = SlotWalk(group: group, indices: indices, instructions: instructions);
        // A slot whose shapes only carve has no surface of its own and is no part; its carves stay in every part.
        var slots = slotOf.Where(predicate: entry => !SdfBoundAlgebra.Carves(blend: ((SdfBlendOp)instructions[entry.Key].Blend))).Select(selector: static entry => entry.Value).Distinct().OrderBy(keySelector: other => ((other == group.Slot) ? int.MinValue : other)).ToArray();

        if (slots.Length < 2) { return [(group.Slot, project(arg1: indices, arg2: null))]; }

        return [.. slots.Select(selector: member => {
            var (kept, first) = OwnPart(indices: indices, instructions: instructions, member: member, slotOf: slotOf);

            return (member, project(arg1: kept, arg2: first));
        })];
    }
    // The slot each shape instruction at `indices` rides, by instruction index, in stream order: the slot its chain's
    // last dynamic transform names since the chain's reset, or the group's own.
    internal static Dictionary<int, int> SlotWalk(SdfMeshBakeGroup group, IReadOnlyList<int> indices, IReadOnlyList<SdfInstruction> instructions) {
        var slotOf = new Dictionary<int, int>();
        var slot = group.Slot;

        foreach (var index in indices) {
            var op = instructions[index].Op;

            var resources = SdfFieldOps.ResourcesOf(value: op);

            if ((resources & SdfFieldResource.ResetSlot) != 0) { slot = group.Slot; }
            if ((resources & SdfFieldResource.DynamicSlot) != 0) { slot = ((int)instructions[index].Data0.X); }
            if ((resources & SdfFieldResource.Shapes) != 0) { slotOf.Add(key: index, value: slot); }
        }

        return slotOf;
    }

    // The group's instruction indices less every surface shape of another slot and the field edits that follow it, and
    // the shapes left first in their field scope, which blend into nothing.
    private static (List<int> Kept, HashSet<int> First) OwnPart(IReadOnlyList<int> indices, IReadOnlyList<SdfInstruction> instructions, int member, Dictionary<int, int> slotOf) {
        var kept = new List<int>();
        var first = new HashSet<int>();
        var empty = new Stack<bool>();
        var dropping = false;
        var open = true;

        // A relief's mask rows are field ops (SdfOpRoles), so they keep or drop with the relief that reads them.
        foreach (var index in indices) {
            var op = instructions[index].Op;

            if (op == SdfOp.ShapeBlend) {
                dropping = ((slotOf[index] != member) && !SdfBoundAlgebra.Carves(blend: ((SdfBlendOp)instructions[index].Blend)));
            } else if (SdfOpRoles.Of(op: op) != SdfOpRole.Field) {
                dropping = false;
            }
            if (dropping) { continue; }
            kept.Add(item: index);
            if (op == SdfOp.PushField) {
                empty.Push(item: open);
                open = true;
            } else if ((op == SdfOp.PopField) && (empty.Count > 0)) {
                open = (empty.Pop() && open);
            } else if ((op == SdfOp.ShapeBlend) && open && !SdfBoundAlgebra.Carves(blend: ((SdfBlendOp)instructions[index].Blend))) {
                _ = first.Add(item: index);
                open = false;
            }
        }

        return (kept, first);
    }

    /// <summary>Measures a baked mesh against its group's field and names its worst clusters by its shapes' own
    /// fields.</summary>
    /// <param name="mesh">The mesh, in the group's frame.</param>
    /// <param name="field">The group's field (<see cref="Field"/>).</param>
    /// <param name="shapes">Each shape's name and own field (<see cref="ShapeFields"/>); shapes sharing a name answer
    /// as the nearest of them.</param>
    /// <param name="options">The thresholds.</param>
    /// <param name="accounted">Surface the caller accounts for apart from the mesh (the parts a coarser level vanishes,
    /// whose error records their own extent), in the mesh's frame: a crossing within a cell of it is not missing; or
    /// <see langword="null"/>.</param>
    /// <param name="refinement">Which cells the bake's refinement flagged for the lattice this mesh was contoured from, in
    /// the mesh's frame (<see cref="SdfMeshAuditReport.Defects"/> reads each defect's cell through it), or
    /// <see langword="null"/> when the mesh was stored rather than baked here and no map exists.</param>
    /// <returns>The report.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/>, <paramref name="field"/>,
    /// <paramref name="shapes"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    public static SdfMeshAuditReport Audit(SdfMesh mesh, SdfFieldEvaluator field, IReadOnlyList<(string Name, SdfFieldEvaluator Field)> shapes, SdfMeshAuditOptions options, SdfMesh? accounted = null, SdfRefinementMap? refinement = null) {
        ArgumentNullException.ThrowIfNull(argument: mesh);
        ArgumentNullException.ThrowIfNull(argument: field);
        ArgumentNullException.ThrowIfNull(argument: shapes);
        ArgumentNullException.ThrowIfNull(argument: options);

        using var sites = new Puck.Abstractions.Memory.RentedScope();
        var reference = mesh;
        using var referenceHeld = reference.Hold();
        var referenceCell = ((options.Level == 0) ? 0f : MedianEdge(edges: Edges(indices: referenceHeld.Indices.Span, welded: mesh.Sites(sites)), positions: referenceHeld.Positions.Span));

        mesh = Surface(mesh: mesh, level: options.Level);
        using var surfaceHeld = mesh.Hold();
        using var accountedHeld = ((accounted ?? mesh).Hold());
        var positions = surfaceHeld.Positions.Span;
        var indices = surfaceHeld.Indices.Span;
        var triangles = mesh.TriangleCount;
        var welded = mesh.Sites(sites);
        var edges = Edges(indices: indices, welded: welded);
        var cell = ((options.Level == 0) ? MedianEdge(edges: edges, positions: positions) : referenceCell);
        var threshold = (options.ErrorCells * cell);
        // A facing is judged against the field within its own triangle: a step much wider than the mesh's cell reads, at a
        // centroid beside a crease or inside a blade thinner than the step, a blend of faces the triangle does not lie on.
        var step = Math.Clamp(value: (GradientCells * cell), min: SdfMeshCpuField.ResolutionSpacing, max: MathF.Max(x: SdfMeshCpuField.ResolutionSpacing, y: options.GradientStep));
        var flagged = new List<Sample>();
        var defects = new List<(SdfMeshDefectClass Class, Vector3 Position)>();

        // Vertices, centroids and edge midpoints, each a distance off the surface. Every field read runs in parallel into
        // its own slot, and the flags are taken after in the serial order, so the report is the same on any schedule.
        var positionMemory = surfaceHeld.Positions;
        var indexMemory = surfaceHeld.Indices;
        var vertexErrors = Distances(count: positions.Length, field: field, point: vertex => positionMemory.Span[vertex]);

        for (var vertex = 0; (vertex < positions.Length); vertex++) {
            FlagOff(cell: cell, error: vertexErrors[vertex], flagged: flagged, point: positions[vertex], threshold: threshold);
            if ((vertexErrors[vertex] > threshold) && (welded.Span[vertex] == vertex)) {
                defects.Add(item: (SdfMeshDefectClass.OffSurfaceVertex, positions[vertex]));
            }
        }

        var centroidErrors = new float[triangles];
        var normalErrors = new float[triangles];
        var faceNormals = new Vector3[triangles];
        var gradients = new Vector3[triangles];
        var deficits = new float[triangles];
        var heights = new float[triangles];
        var loose = new List<Vector3>();
        var slivers = 0;

        var centroids = new Vector3[triangles];
        var sliver = new bool[triangles];
        ForEach(count: triangles, least: AuditRun, body: triangle => {
            var (a, b, c) = SdfMeshTriangle.Corners(indices: indexMemory.Span, positions: positionMemory.Span, triangle: triangle);
            var cross = Vector3.Cross(vector1: (b - a), vector2: (c - a));
            var longest = MathF.Max(x: Vector3.DistanceSquared(value1: a, value2: b), y: MathF.Max(x: Vector3.DistanceSquared(value1: b, value2: c), y: Vector3.DistanceSquared(value1: c, value2: a)));
            var centroid = (((a + b) + c) / 3f);

            var ratio = ((longest <= 0f) ? 0f : (cross.Length() / longest));

            sliver[triangle] = (ratio < SdfContourFacing.SliverRatio);
            heights[triangle] = ((longest > 0f) ? (cross.Length() / MathF.Sqrt(x: longest)) : 0f);
            faceNormals[triangle] = FaceNormal(a: a, b: b, c: c);
            centroids[triangle] = centroid;
            centroidErrors[triangle] = MathF.Abs(x: Distance(field: field, point: centroid));
            var slope = field.TryGradient(position: Fixed(centroid), gradient: out var walked, localSpacing: FixedQ4816.FromDouble(value: step))
                ? walked.ToVector3()
                : Slope(field: field, point: centroid, step: step);
            var steepness = slope.Length();

            gradients[triangle] = ((steepness > 0f) ? (slope / steepness) : Vector3.Zero);
            deficits[triangle] = ((steepness > 0f) ? (1f - steepness) : float.NaN);
        });
        for (var triangle = 0; (triangle < triangles); triangle++) {
            slivers += (sliver[triangle] ? 1 : 0);
            FlagOff(cell: cell, error: centroidErrors[triangle], flagged: flagged, point: centroids[triangle], threshold: threshold);
            if (deficits[triangle] > (1f - options.LooseSlope)) { loose.Add(item: centroids[triangle]); }
        }

        // The mesh winds one way; a triangle is judged against the way most of them wind.
        var winding = Winding(faceNormals: faceNormals, gradients: gradients);
        var flipped = 0;
        var normals = surfaceHeld.Normals.Span;
        var shadingErrors = new float[(normals.IsEmpty ? 0 : triangles)];

        for (var triangle = 0; (triangle < triangles); triangle++) {
            var centroid = centroids[triangle];

            // A flat field or a degenerate triangle gives nothing to judge a facing against.
            if ((gradients[triangle] == Vector3.Zero) || (faceNormals[triangle] == Vector3.Zero)) {
                normalErrors[triangle] = float.NaN;
                if (!normals.IsEmpty) { shadingErrors[triangle] = float.NaN; }
                continue;
            }

            // The shading normal each corner carries, against the gradient at the centroid: the face's side of a crease,
            // which a crease vertex's split copy on this triangle answers for.
            if (!normals.IsEmpty) {
                var worst = 0f;

                var straying = Vector3.Zero;

                for (var corner = 0; (corner < 3); corner++) {
                    var unit = Unit(normal: normals[((int)indices[((3 * triangle) + corner)])]);
                    var angle = Angle(first: unit, second: gradients[triangle]);

                    if (angle > worst) {
                        worst = angle;
                        straying = unit;
                    }
                }
                shadingErrors[triangle] = worst;
                if (worst > options.NormalDegrees) {
                    flagged.Add(item: new Sample(Kind: SampleKind.Shaded, Position: centroid, Severity: (worst / 90f), Value: worst) { Facing = straying, Gradient = gradients[triangle] });
                }
            }

            var degrees = Angle(first: (winding * faceNormals[triangle]), second: gradients[triangle]);

            normalErrors[triangle] = degrees;
            if (Flips(faceNormal: faceNormals[triangle], gradient: gradients[triangle], winding: winding)) {
                flipped++;
                defects.Add(item: (Narrowness(cell: cell, height: heights[triangle]), centroid));
            }
            if (degrees > options.NormalDegrees) {
                flagged.Add(item: new Sample(Kind: SampleKind.Turned, Position: centroid, Severity: (degrees / 90f), Value: degrees) { Facing = (winding * faceNormals[triangle]), Gradient = gradients[triangle] });
            }
        }

        var roughErrors = Rough(cell: cell, field: field, flagged: flagged, normals: normals, options: options, positionMemory: positionMemory, welded: welded);

        // Edges: midpoints off the surface, folds, open and non-manifold edges.
        var edgeKeys = edges.Keys.ToArray();
        var midpointErrors = Distances(count: edgeKeys.Length, field: field, point: at => ((positionMemory.Span[edgeKeys[at].First] + positionMemory.Span[edgeKeys[at].Second]) * 0.5f));
        var folds = 0;
        var creaseFolds = 0;
        var open = 0;
        var nonManifold = 0;
        var edge = 0;

        foreach (var ((first, second), held) in edges) {
            var midpoint = ((positions[first] + positions[second]) * 0.5f);

            FlagOff(cell: cell, error: midpointErrors[edge++], flagged: flagged, point: midpoint, threshold: threshold);
            if (held.Count == 1) {
                open++;
                defects.Add(item: (SdfMeshDefectClass.Other, midpoint));
            } else if (held.Count > 2) {
                nonManifold++;
                flagged.Add(item: new Sample(Kind: SampleKind.Folded, Position: midpoint, Severity: 1f, Value: 0f));
                defects.Add(item: (SdfMeshDefectClass.Other, midpoint));
            } else if ((faceNormals[held.First] != Vector3.Zero) && (faceNormals[held.Second] != Vector3.Zero) && (Vector3.Dot(vector1: faceNormals[held.First], vector2: faceNormals[held.Second]) < FoldDot)) {
                // A turn the field makes itself is its crease, not a fold: a carve's rim or a groove's lip turns past 120
                // degrees where the cutting shape meets a face steeply, and both triangles there face the field.
                if ((normalErrors[held.First] <= options.NormalDegrees) && (normalErrors[held.Second] <= options.NormalDegrees)) {
                    creaseFolds++;
                    continue;
                }
                folds++;
                flagged.Add(item: new Sample(Kind: SampleKind.Folded, Position: midpoint, Severity: 1f, Value: 0f));
                defects.Add(item: (Narrowness(cell: cell, height: MathF.Min(x: heights[held.First], y: heights[held.Second])), midpoint));
            }
        }

        var (crossings, missing, closed, deviation) = Missing(accounted: ((accounted is null) ? null : (accountedHeld.Positions, accountedHeld.Indices)), cell: cell, closedAir: refinement?.ClosedAir ?? default, defects: defects, field: field, flagged: flagged, indices: indices, mesh: reference, options: options, positions: positions);
        var clusters = Cluster(cell: cell, flagged: flagged)
            .Take(count: options.Clusters)
            .Select(selector: cluster => cluster with { Shapes = Nearest(count: options.Shapes, probes: cluster.Probes, shapes: shapes) })
            .ToArray();

        return new SdfMeshAuditReport(
            Cell: cell,
            CentroidError: Statistic(over: threshold, values: centroidErrors),
            Clusters: clusters,
            Crossings: crossings,
            ClosedCrossings: closed,
            Flipped: flipped,
            Folds: folds,
            SlopeDeficit: Statistic(over: (1f - options.LooseSlope), values: deficits),
            LooseShapes: Tally(count: options.Shapes, points: loose, reach: (2f * cell), shapes: shapes, step: options.GradientStep),
            MidpointError: Statistic(over: threshold, values: midpointErrors),
            MissingCrossings: missing,
            NonManifoldEdges: nonManifold,
            NormalError: Statistic(over: options.NormalDegrees, values: normalErrors),
            ShadingError: Statistic(over: options.NormalDegrees, values: shadingErrors),
            OpenEdges: open,
            RoughError: Statistic(over: options.RoughDegrees, values: roughErrors),
            Score: flagged.Sum(selector: static sample => sample.Severity),
            Slivers: slivers,
            Triangles: triangles,
            VertexError: Statistic(over: threshold, values: vertexErrors),
            Vertices: positions.Length
        ) { CreaseFolds = creaseFolds, MissingExtent = deviation, Defects = Tally(defects: defects, refinement: refinement) };
    }
    // The class of a flipped triangle or a fold by its smallest height over the mesh's cell.
    private static SdfMeshDefectClass Narrowness(float cell, float height) {
        var share = (height / cell);

        return ((share < CreaseSliverHeight) ? SdfMeshDefectClass.CreaseSliver : ((share < NarrowFaceHeight) ? SdfMeshDefectClass.NarrowFace : SdfMeshDefectClass.Other));
    }
    // Each class's items, split by what the refinement did with the cell each lies in; every item reads unknown with no map.
    private static SdfMeshDefectTally[] Tally(List<(SdfMeshDefectClass Class, Vector3 Position)> defects, SdfRefinementMap? refinement) =>
        [.. Enum.GetValues<SdfMeshDefectClass>().Select(selector: defect => {
            var of = defects.Where(predicate: item => (item.Class == defect)).ToArray();
            var flags = of.Select(selector: item => ((refinement is null) ? SdfCellFlag.Outside : refinement.Flag(point: item.Position))).ToArray();

            return new SdfMeshDefectTally(
                Class: defect,
                Count: of.Length,
                NotScanned: flags.Count(predicate: static flag => (flag == SdfCellFlag.NotScanned)),
                LatticeUnrefined: flags.Count(predicate: static flag => (flag == SdfCellFlag.LatticeUnrefined)),
                Measured: flags.Count(predicate: static flag => (flag == SdfCellFlag.Measured)),
                Ring: flags.Count(predicate: static flag => (flag == SdfCellFlag.Ring)),
                Unflagged: flags.Count(predicate: static flag => (flag == SdfCellFlag.Unflagged)),
                Unknown: flags.Count(predicate: static flag => (flag == SdfCellFlag.Outside))
            ) { Thin = ((refinement is null) ? 0 : of.Count(predicate: item => refinement.IsThin(point: item.Position))) };
        })];
    /// <summary>Builds the evaluator that reads a projected field as the renderer samples it
    /// (<see cref="SdfFieldReading.Render"/>), or says why none reads it: a projection the evaluator refuses by name, or
    /// one whose arithmetic faults, which is an evaluator defect reported against the field rather than thrown through an
    /// audit of many.</summary>
    /// <param name="projection">The projected field (<see cref="Field"/>, <see cref="ShapeFields"/>).</param>
    /// <param name="field">The evaluator, when this returns <see langword="true"/>.</param>
    /// <param name="refusal">Why no evaluator reads the field, when this returns <see langword="false"/>.</param>
    /// <param name="glyphAtlas">The atlas bound for glyphs in the field.</param>
    /// <param name="glyphCell">The bake's minimum cell for lettering in metres.</param>
    /// <returns><see langword="true"/> when the evaluator reads the field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="projection"/> is <see langword="null"/>.</exception>
    public static bool TryEvaluator(SdfFieldProjection projection, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfFieldEvaluator? field, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: false)] out string? refusal, Puck.Text.FontAtlasImageData? glyphAtlas = null, float glyphCell = 0f) {
        ArgumentNullException.ThrowIfNull(argument: projection);

        try {
            field = RenderEvaluator(projection: projection, glyphAtlas: glyphAtlas, glyphCell: glyphCell);
            refusal = null;

            return true;
        } catch (Exception exception) when ((exception is ArgumentException or ArithmeticException)) {
            var message = exception.Message;
            var end = message.IndexOf(comparisonType: StringComparison.Ordinal, value: ". ");

            field = null;
            refusal = $"{((exception is ArgumentException) ? "refused" : "failed")}: {((end < 0) ? message : message[..(end + 1)])}";

            return false;
        }
    }
    /// <summary>Reads a field at a point in its frame.</summary>
    /// <param name="field">The field.</param>
    /// <param name="point">The point, in metres.</param>
    /// <returns>The field's value, in metres, or <see cref="float.NaN"/> where the field answers nothing.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is <see langword="null"/>.</exception>
    public static float Distance(SdfFieldEvaluator field, Vector3 point) {
        ArgumentNullException.ThrowIfNull(argument: field);

        return (field.TryDistance(distance: out var distance, material: out _, position: Fixed(point: point)) ? (float)((double)distance) : float.NaN);
    }

    // A short tape costs less to walk directly than to index and look up a region.
    internal static SdfFieldEvaluator RenderEvaluator(SdfFieldProjection projection, Puck.Text.FontAtlasImageData? glyphAtlas = null, float glyphCell = 0f) =>
        new(projection: projection, reading: SdfFieldReading.Render, regional: projection.InstructionCount > 32, glyphAtlas: glyphAtlas, glyphCell: glyphCell);

    // Slot poses for a group's frame: the group's keyed poses directly when no override is passed, or overridden by
    // slot offset for a posed skin audit.
    private static IReadOnlyDictionary<int, DynamicTransform> ResolvedPoses(SdfMeshBakeGroup group, IReadOnlyDictionary<int, DynamicTransform>? poses) {
        if (poses is null) { return group.Geometry.Poses; }

        var resolved = new Dictionary<int, DynamicTransform>(capacity: group.Geometry.Poses.Count);

        foreach (var (slot, pose) in group.Geometry.Poses) {
            resolved[slot] = (poses.TryGetValue(key: (slot - group.Slot), value: out var current) ? current : pose);
        }

        return resolved;
    }
    // The angle between two unit vectors, in degrees; a right angle where either is zero.
    private static float Angle(Vector3 first, Vector3 second) =>
        float.RadiansToDegrees(radians: MathF.Acos(x: Math.Clamp(value: Vector3.Dot(vector1: first, vector2: second), min: -1f, max: 1f)));
    internal static FixedPosition Fixed(Vector3 point) => FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: point));
    // The field's magnitude at each of `count` points, read in parallel; NaN where the field answers nothing.
    private static float[] Distances(int count, SdfFieldEvaluator field, Func<int, Vector3> point) {
        var errors = new float[count];

        ForEach(count: count, least: AuditRun, body: at => errors[at] = MathF.Abs(x: Distance(field: field, point: point(arg: at))));
        return errors;
    }

    private static void FlagOff(List<Sample> flagged, float cell, Vector3 point, float threshold, float error) {
        if (error > threshold) {
            flagged.Add(item: new Sample(Kind: SampleKind.Off, Position: point, Severity: (error / cell), Value: error));
        }
    }
    // The field's gradient at a point by central differences a step either way along each axis, unnormalized: a distance
    // field's has length one, a loose bound's less.
    private static Vector3 Slope(SdfFieldEvaluator field, Vector3 point, float step) {
        var x = (Distance(field: field, point: (point + new Vector3(x: step, y: 0f, z: 0f))) - Distance(field: field, point: (point - new Vector3(x: step, y: 0f, z: 0f))));
        var y = (Distance(field: field, point: (point + new Vector3(x: 0f, y: step, z: 0f))) - Distance(field: field, point: (point - new Vector3(x: 0f, y: step, z: 0f))));
        var z = (Distance(field: field, point: (point + new Vector3(x: 0f, y: 0f, z: step))) - Distance(field: field, point: (point - new Vector3(x: 0f, y: 0f, z: step))));
        var slope = (new Vector3(x: x, y: y, z: z) / (2f * step));

        return ((float.IsFinite(f: slope.X) && float.IsFinite(f: slope.Y) && float.IsFinite(f: slope.Z)) ? slope : Vector3.Zero);
    }
    // Each smooth vertex's shading normal against the field's gradient at the vertex across RoughCells of a cell, in
    // degrees, one entry per welded position (NaN for a copy, a crease or a mesh with no normals), flagging those past
    // RoughDegrees. A smooth vertex is one whose copies all carry one normal: at a crease each copy carries its own face's
    // side, which no single gradient at the shared position answers, and the shading check (Shaded) judges those. The
    // shading check compares a corner against the gradient at its triangle's centroid, which the surface's curvature over
    // half a cell turns as far as relief does; measured at the vertex, a smooth bake's normal is the field's gradient, so
    // what is left is relief under the cell, such as a field whose rounding the bake's gradient taps read.
    private static float[] Rough(SdfFieldEvaluator field, ReadOnlyMemory<Vector3> positionMemory, ReadOnlySpan<Vector3> normals, ReadOnlyMemory<int> welded, float cell, SdfMeshAuditOptions options, List<Sample> flagged) {
        var positions = positionMemory.Span;
        var errors = new float[(normals.IsEmpty ? 0 : positions.Length)];

        if (normals.IsEmpty) { return errors; }
        Array.Fill(array: errors, value: float.NaN);

        var creased = new bool[positions.Length];

        for (var vertex = 0; (vertex < positions.Length); vertex++) {
            var root = welded.Span[vertex];

            if ((root != vertex) && !(Vector3.Dot(vector1: Unit(normal: normals[vertex]), vector2: Unit(normal: normals[root])) >= CopyAgreement)) {
                creased[root] = true;
            }
        }

        var step = MathF.Max(x: RoughStepFloor, y: (options.RoughCells * cell));
        // The stencils run in parallel, each into its vertex's slot; the flags are taken after in vertex order.
        var smooth = new bool[positions.Length];
        var slopes = new Vector3[positions.Length];

        for (var vertex = 0; (vertex < positions.Length); vertex++) {
            smooth[vertex] = ((welded.Span[vertex] == vertex) && !creased[vertex] && (Unit(normal: normals[vertex]) != Vector3.Zero));
        }
        ForEach(count: positions.Length, least: AuditRun, body: vertex => {
            if (smooth[vertex]) { slopes[vertex] = Slope(field: field, point: positionMemory.Span[vertex], step: step); }
        });
        for (var vertex = 0; (vertex < positions.Length); vertex++) {
            if (!smooth[vertex]) { continue; }

            var normal = Unit(normal: normals[vertex]);
            var slope = slopes[vertex];
            var length = slope.Length();

            if (!(length > 0f)) { continue; }

            var gradient = (slope / length);
            var degrees = Angle(first: normal, second: gradient);

            errors[vertex] = degrees;
            if (degrees > options.RoughDegrees) {
                flagged.Add(item: new Sample(Kind: SampleKind.Rough, Position: positions[vertex], Severity: (degrees / 90f), Value: degrees) { Facing = normal, Gradient = gradient });
            }
        }

        return errors;
    }
    private static Vector3 Unit(Vector3 normal) => VectorFunctions.NormalizeOr(fallback: Vector3.Zero, value: normal);

    /// <summary>Reads a field's unit gradient at a point in its frame.</summary>
    /// <param name="field">The field.</param>
    /// <param name="point">The point, in metres.</param>
    /// <param name="step">The probe step, in metres.</param>
    /// <returns>The unit gradient, or zero where the field answers none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is <see langword="null"/>.</exception>
    public static Vector3 Gradient(SdfFieldEvaluator field, Vector3 point, float step) {
        ArgumentNullException.ThrowIfNull(argument: field);

        return (field.TryFieldGradient(epsilon: FixedQ4816.FromDouble(value: step), gradient: out var gradient, position: Fixed(point: point)) ? gradient.ToVector3() : Vector3.Zero);
    }
    /// <summary>Counts a mesh's open and non-manifold edges as <see cref="Audit"/> does, with no field: vertices at one
    /// position are one, and an edge a single triangle holds is open.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns>The edges one triangle alone holds, the edges more than two triangles hold, and for each triangle whether
    /// it holds an open edge.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static (int Open, int NonManifold, bool[] OpenTriangles) EdgeCounts(SdfMesh mesh) {
        ArgumentNullException.ThrowIfNull(argument: mesh);

        using var sites = new Puck.Abstractions.Memory.RentedScope();
        using var surface = mesh.Hold();
        var edges = Edges(indices: surface.Indices.Span, welded: mesh.Sites(sites));
        var openTriangles = new bool[mesh.TriangleCount];
        var open = 0;
        var nonManifold = 0;

        foreach (var held in edges.Values) {
            if (held.Count == 1) {
                open++;
                openTriangles[held.First] = true;
            } else if (held.Count > 2) {
                nonManifold++;
            }
        }

        return (open, nonManifold, openTriangles);
    }

    // Each vertex's first vertex at the same position: the contour splits a vertex at creases and material boundaries
    // into copies that share it.
    // Every welded edge, ordered by its first appearance, with the triangles that hold it.
    private static Dictionary<(int First, int Second), Held> Edges(ReadOnlySpan<uint> indices, ReadOnlyMemory<int> welded) {
        var edges = new Dictionary<(int First, int Second), Held>();

        for (var triangle = 0; (triangle < (indices.Length / 3)); triangle++) {
            for (var corner = 0; (corner < 3); corner++) {
                var a = welded.Span[((int)indices[((3 * triangle) + corner)])];
                var b = welded.Span[((int)indices[((3 * triangle) + ((corner + 1) % 3))])];

                if (a == b) { continue; }

                var key = ((a < b) ? (a, b) : (b, a));

                edges[key] = (edges.TryGetValue(key: key, value: out var held) ? held.With(triangle: triangle) : new Held(Count: 1, First: triangle, Second: -1));
            }
        }

        return edges;
    }
    private static float MedianEdge(Dictionary<(int First, int Second), Held> edges, ReadOnlySpan<Vector3> positions) {
        if (edges.Count == 0) { return 0f; }

        var lengths = new float[edges.Count];
        var at = 0;

        foreach (var (first, second) in edges.Keys) {
            lengths[at++] = Vector3.Distance(value1: positions[first], value2: positions[second]);
        }
        Array.Sort(array: lengths);

        return OrderStatistics.Quantile(ascending: lengths, fraction: 0.5);
    }

    internal static SdfMeshAuditStatistic Statistic(float[] values, float over) {
        var finite = values.Where(predicate: static value => float.IsFinite(f: value)).ToArray();

        if (finite.Length == 0) { return default; }
        Array.Sort(array: finite);

        return new SdfMeshAuditStatistic(
            Count: finite.Length,
            Max: finite[^1],
            Over: finite.Count(predicate: value => (value > over)),
            P50: OrderStatistics.Quantile(ascending: finite, fraction: 0.5),
            P99: OrderStatistics.Quantile(ascending: finite, fraction: 0.99)
        );
    }

    // The field's zero set on a lattice over the mesh's box: each lattice edge whose ends differ in sign holds a crossing,
    // refined by bisection and flagged where no triangle, of the mesh or of the accounted surface, lies within a cell of it.
    private static (int Crossings, int Missing, int Closed, float Deviation) Missing(SdfFieldEvaluator field, SdfMesh mesh, ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices, float cell, SdfMeshAuditOptions options, List<Sample> flagged, List<(SdfMeshDefectClass Class, Vector3 Position)> defects, (ReadOnlyMemory<Vector3> Positions, ReadOnlyMemory<uint> Indices)? accounted, ReadOnlyMemory<Vector3> closedAir) {
        if ((positions.Length == 0) || !(cell > 0f)) { return default; }

        var boundLow = mesh.PositionLow;
        var boundHigh = mesh.PositionHigh;
        var meshLow = boundLow - new Vector3(3f * cell);
        var meshHigh = boundHigh + new Vector3(3f * cell);
        var deviation = 0f;
        using var triangles = new SdfMeshTriangleGrid(cellSize: (2f * cell), indices: indices, positions: positions);
        using var excused = ((accounted is not { } surface) ? null : new SdfMeshTriangleGrid(cellSize: (2f * cell), indices: surface.Indices.Span, positions: surface.Positions.Span));
        var closedIndices = new uint[closedAir.Length];

        for (var corner = 0; (corner < closedIndices.Length); corner++) { closedIndices[corner] = (uint)corner; }
        using var closures = (closedAir.IsEmpty ? null : new SdfMeshTriangleGrid(cellSize: (2f * cell), indices: closedIndices, positions: closedAir.Span));
        var crossings = 0;
        var missing = 0;
        var closed = 0;

        // Preserve the mesh-local witness spacing. Enlarging that box to a loose authored bound
        // would hide small features on the mesh that actually landed. A second pass covers only
        // crossings absent from the first box, including a separate component omitted entirely.
        Scan(meshLow, meshHigh, positions, indices, outsideOnly: false);
        if (options.AuthoredBounds is { } authored &&
            (Vector3.Min(authored.Low, meshLow) != meshLow || Vector3.Max(authored.High, meshHigh) != meshHigh)) {
            Scan(authored.Low - new Vector3(cell), authored.High + new Vector3(cell), positions, indices, outsideOnly: true);
        }
        return (crossings, missing, closed, deviation);

        void Scan(Vector3 low, Vector3 high, ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices, bool outsideOnly) {
            var extent = (high - low);
            var spacing = MathF.Max(x: (VectorFunctions.MaxComponent(value: extent) /(Math.Max(val1: options.MissingSamples, val2: 2) - 1)), y: (1.5f * cell));
            var dims = SdfMeshLattice.Dims(cell: spacing, extent: extent);
            var values = new float[((dims.X * dims.Y) * dims.Z)];

            Vector3 PointAt(int x, int y, int z) => (low + (new Vector3(x: x, y: y, z: z) * spacing));
            int At(int x, int y, int z) => ((((z * dims.Y) + y) * dims.X) + x);

            ForEach(count: dims.Z, least: 1, body: z => {
                for (var y = 0; (y < dims.Y); y++) {
                    for (var x = 0; (x < dims.X); x++) {
                        values[At(x: x, y: y, z: z)] = Distance(field: field, point: PointAt(x: x, y: y, z: z));
                    }
                }
            });

            void Edge(int x0, int y0, int z0, int x1, int y1, int z1, ReadOnlySpan<Vector3> mesh, ReadOnlySpan<uint> corners) {
                var v0 = values[At(x: x0, y: y0, z: z0)];
                var v1 = values[At(x: x1, y: y1, z: z1)];

                if (!float.IsFinite(f: v0) || !float.IsFinite(f: v1) || ((v0 < 0f) == (v1 < 0f))) { return; }

                var inside = ((v0 < 0f) ? PointAt(x: x0, y: y0, z: z0) : PointAt(x: x1, y: y1, z: z1));
                var outside = ((v0 < 0f) ? PointAt(x: x1, y: y1, z: z1) : PointAt(x: x0, y: y0, z: z0));

                for (var step = 0; (step < Bisections); step++) {
                    var middle = ((inside + outside) * 0.5f);

                    if (Distance(field: field, point: middle) < 0f) { inside = middle; } else { outside = middle; }
                }

                var crossing = ((inside + outside) * 0.5f);
                if (outsideOnly && Vector3.Clamp(crossing, meshLow, meshHigh) == crossing) { return; }
                var nearest = triangles.Nearest(indices: corners, point: crossing, positions: mesh, reach: (4f * cell));

                crossings++;
                if ((nearest > cell) && ((excused is null) || (excused.Nearest(indices: accounted!.Value.Indices.Span, point: crossing, positions: accounted.Value.Positions.Span, reach: (4f * cell)) > cell))) {
                    if ((closures is not null) && (closures.Nearest(indices: closedIndices, point: crossing, positions: closedAir.Span, reach: (2f * cell)) <= cell)) {
                        closed++;
                        return;
                    }
                    var beyond = Vector3.Distance(crossing, Vector3.Clamp(crossing, boundLow, boundHigh));
                    deviation = MathF.Max(deviation, beyond);
                    nearest = MathF.Max(nearest, beyond);
                    missing++;
                    flagged.Add(item: new Sample(Kind: SampleKind.Missing, Position: crossing, Severity: (nearest / cell), Value: nearest));
                    defects.Add(item: (SdfMeshDefectClass.ShortTip, crossing));
                }
            }

            for (var z = 0; (z < dims.Z); z++) {
                for (var y = 0; (y < dims.Y); y++) {
                    for (var x = 0; (x < dims.X); x++) {
                        if ((x + 1) < dims.X) { Edge(corners: indices, mesh: positions, x0: x, x1: (x + 1), y0: y, y1: y, z0: z, z1: z); }
                        if ((y + 1) < dims.Y) { Edge(corners: indices, mesh: positions, x0: x, x1: x, y0: y, y1: (y + 1), z0: z, z1: z); }
                        if ((z + 1) < dims.Z) { Edge(corners: indices, mesh: positions, x0: x, x1: x, y0: y, y1: y, z0: z, z1: (z + 1)); }
                    }
                }
            }

        }
    }
    // The flagged samples joined into clusters, each sample with every other within a cell and a half (five millimetres
    // at the least), worst first; ties fall to the cluster nearest the frame's origin along x, then y, then z.
    private static List<SdfMeshAuditCluster> Cluster(List<Sample> flagged, float cell) {
        var reach = MathF.Max(x: (1.5f * cell), y: 0.005f);
        using var clusters = new DisjointSet(count: flagged.Count);
        var buckets = new Dictionary<(int, int, int), List<int>>();

        (int, int, int) Bucket(Vector3 point) => SdfMeshLattice.CellOf(cell: new Vector3(value: reach), point: point);
        int Root(int sample) => clusters.Find(element: sample);

        for (var sample = 0; (sample < flagged.Count); sample++) {
            var (bx, by, bz) = Bucket(point: flagged[sample].Position);

            for (var dz = -1; (dz <= 1); dz++) {
                for (var dy = -1; (dy <= 1); dy++) {
                    for (var dx = -1; (dx <= 1); dx++) {
                        if (!buckets.TryGetValue(key: ((bx + dx), (by + dy), (bz + dz)), value: out var near)) { continue; }
                        foreach (var other in near) {
                            if (Vector3.Distance(value1: flagged[sample].Position, value2: flagged[other].Position) <= reach) {
                                clusters.Union(first: sample, second: other);
                            }
                        }
                    }
                }
            }
            if (!buckets.TryGetValue(key: (bx, by, bz), value: out var own)) {
                own = [];
                buckets.Add(key: (bx, by, bz), value: own);
            }
            own.Add(item: sample);
        }

        return [.. Enumerable.Range(start: 0, count: flagged.Count)
            .GroupBy(keySelector: Root)
            .Select(selector: members => {
                var samples = members.Select(selector: member => flagged[member]).ToArray();
                var low = samples.Aggregate(seed: new Vector3(value: float.MaxValue), func: static (bound, sample) => Vector3.Min(value1: bound, value2: sample.Position));
                var high = samples.Aggregate(seed: new Vector3(value: float.MinValue), func: static (bound, sample) => Vector3.Max(value1: bound, value2: sample.Position));
                var center = (samples.Aggregate(seed: Vector3.Zero, func: static (sum, sample) => (sum + sample.Position)) / samples.Length);

                return new SdfMeshAuditCluster(
                    Center: center,
                    Extent: (high - low),
                    Folded: samples.Count(predicate: static sample => (sample.Kind == SampleKind.Folded)),
                    Missing: samples.Count(predicate: static sample => (sample.Kind == SampleKind.Missing)),
                    Off: samples.Count(predicate: static sample => (sample.Kind == SampleKind.Off)),
                    Samples: samples.Length,
                    Score: samples.Sum(selector: static sample => sample.Severity),
                    Shapes: [],
                    Shaded: samples.Count(predicate: static sample => (sample.Kind == SampleKind.Shaded)),
                    Turned: samples.Count(predicate: static sample => (sample.Kind == SampleKind.Turned)),
                    WorstError: samples.Where(predicate: static sample => (sample.Kind is SampleKind.Off or SampleKind.Missing)).Select(selector: static sample => sample.Value).DefaultIfEmpty(defaultValue: 0f).Max(),
                    WorstNormal: samples.Where(predicate: static sample => (sample.Kind is SampleKind.Turned or SampleKind.Shaded or SampleKind.Rough)).Select(selector: static sample => sample.Value).DefaultIfEmpty(defaultValue: 0f).Max()
                ) {
                    Rough = samples.Count(predicate: static sample => (sample.Kind == SampleKind.Rough)),
                    Axis = Spread(center: center, samples: samples),
                    Probes = [.. Enumerable.Range(start: 0, count: Math.Min(val1: samples.Length, val2: ProbeCount)).Select(selector: probe => samples[((probe * samples.Length) / Math.Min(val1: samples.Length, val2: ProbeCount))].Position)],
                    Worst = samples.MaxBy(keySelector: static sample => sample.Severity).Position,
                    WorstFacing = samples.MaxBy(keySelector: static sample => sample.Severity).Facing,
                    WorstGradient = samples.MaxBy(keySelector: static sample => sample.Severity).Gradient,
                };
            })
            .OrderByDescending(keySelector: static cluster => cluster.Score)
            .ThenBy(keySelector: static cluster => cluster.Center.X)
            .ThenBy(keySelector: static cluster => cluster.Center.Y)
            .ThenBy(keySelector: static cluster => cluster.Center.Z)];
    }
    // The direction samples spread along most: the principal axis of their scatter about the center, by power iteration
    // from a fixed start.
    private static Vector3 Spread(Vector3 center, Sample[] samples) {
        var (xx, xy, xz, yy, yz, zz) = (0f, 0f, 0f, 0f, 0f, 0f);

        foreach (var sample in samples) {
            var d = (sample.Position - center);

            (xx, xy, xz, yy, yz, zz) = ((xx + (d.X * d.X)), (xy + (d.X * d.Y)), (xz + (d.X * d.Z)), (yy + (d.Y * d.Y)), (yz + (d.Y * d.Z)), (zz + (d.Z * d.Z)));
        }

        var axis = Vector3.Normalize(value: new Vector3(x: 1f, y: 0.7f, z: 0.4f));

        for (var step = 0; (step < 32); step++) {
            var next = new Vector3(
                x: (((xx * axis.X) + (xy * axis.Y)) + (xz * axis.Z)),
                y: (((xy * axis.X) + (yy * axis.Y)) + (yz * axis.Z)),
                z: (((xz * axis.X) + (yz * axis.Y)) + (zz * axis.Z))
            );

            if (!(next.LengthSquared() > 0f)) { return axis; }
            axis = Vector3.Normalize(value: next);
        }

        return axis;
    }
    // Which shape makes the field loose at each point, tallied one entry a name, most first: of the shapes whose own
    // surfaces lie within reach of the point, the one whose own field is loosest there, or of them all when none is
    // within reach.
    private static SdfMeshAuditShapeCount[] Tally(List<Vector3> points, IReadOnlyList<(string Name, SdfFieldEvaluator Field)> shapes, float reach, float step, int count) {
        if (shapes.Count == 0) { return []; }

        var tally = new Dictionary<string, int>(comparer: StringComparer.Ordinal);
        var side = new Vector3(MathF.Max(8f * reach, SdfMeshCpuField.ResolutionSpacing));
        var bucketOf = new int[points.Count];
        var buckets = new Dictionary<(int X, int Y, int Z), int>();
        var occupied = new List<(int X, int Y, int Z)>();

        for (var at = 0; (at < points.Count); at++) {
            var key = SdfMeshLattice.CellOf(points[at], side);

            if (!buckets.TryGetValue(key, out bucketOf[at])) {
                bucketOf[at] = occupied.Count;
                buckets.Add(key, occupied.Count);
                occupied.Add(key);
            }
        }

        // One bounds walk per occupied bucket can rule out an operand for every point in the bucket. The buckets' walks
        // and then the points' run in parallel, each into its own slot, and the tally is taken after in point order.
        var candidatesOf = new int[occupied.Count][];

        ForEach(count: occupied.Count, least: 1, body: at => {
            var key = occupied[at];
            var low = new Vector3(key.X, key.Y, key.Z) * side;
            // Pad the bucket for float indexing and the evaluator's point quantization.
            var pad = Vector3.Abs(low + side) * (4f * 1.1920929e-7f) + new Vector3(SdfMeshCpuField.ResolutionSpacing);
            var lower = Fixed(low - pad);
            var upper = Fixed(low + side + pad);
            candidatesOf[at] = [.. Enumerable.Range(0, shapes.Count).Where(index =>
                !shapes[index].Field.TryDistanceBounds(lower, upper, out var bound) ||
                ((float)(double)bound.Lower <= reach && (float)(double)bound.Upper >= -reach))];
        });

        var loosest = new int[points.Count];

        ForEach(count: points.Count, least: 1, body: at => {
            var point = points[at];
            var best = -1;
            var slope = float.PositiveInfinity;
            foreach (var index in candidatesOf[bucketOf[at]]) {
                var field = shapes[index].Field;
                if (!(MathF.Abs(Distance(field, point)) <= reach)) { continue; }
                Take(index, field);
            }
            // Preserve the audit's fallback attribution when none of the operands is near the composed surface.
            if (best < 0) {
                for (var index = 0; index < shapes.Count; index++) {
                    var field = shapes[index].Field;
                    if (float.IsFinite(Distance(field, point))) { Take(index, field); }
                }
            }
            loosest[at] = best;

            void Take(int index, SdfFieldEvaluator field) {
                var candidate = Slope(field, point, step).Length();
                if ((best < 0) || (candidate < slope)) { (best, slope) = (index, candidate); }
            }
        });
        foreach (var best in loosest) {
            if (best < 0) { continue; }
            var named = shapes[best].Name;
            tally[named] = (tally.GetValueOrDefault(key: named) + 1);
        }

        return [.. tally
            .OrderByDescending(keySelector: static entry => entry.Value)
            .ThenBy(keySelector: static entry => entry.Key, comparer: StringComparer.Ordinal)
            .Take(count: count)
            .Select(selector: static entry => new SdfMeshAuditShapeCount(Count: entry.Value, Name: entry.Key))];
    }
    // The shapes whose own surfaces lie nearest a cluster, one entry a name: each shape's field at every probe, a name's
    // nearest shape there, and the name's median over the probes, so a cluster strung along an edge names the shape whose
    // surface the edge follows rather than whatever lies nearest its centroid.
    private static SdfMeshAuditShape[] Nearest(IReadOnlyList<Vector3> probes, IReadOnlyList<(string Name, SdfFieldEvaluator Field)> shapes, int count) {
        if (probes.Count == 0) { return []; }

        return [.. shapes
            .GroupBy(keySelector: static shape => shape.Name, comparer: StringComparer.Ordinal)
            .Select(selector: named => {
                var distances = probes
                    .Select(selector: probe => named.Select(selector: shape => Distance(field: shape.Field, point: probe)).Where(predicate: static distance => float.IsFinite(f: distance)).DefaultIfEmpty(defaultValue: float.NaN).MinBy(keySelector: MathF.Abs))
                    .Where(predicate: static distance => float.IsFinite(f: distance))
                    .OrderBy(keySelector: MathF.Abs)
                    .ToArray();

                return new SdfMeshAuditShape(Distance: ((distances.Length == 0) ? float.NaN : distances[((distances.Length - 1) / 2)]), Name: named.Key);
            })
            .Where(predicate: static shape => float.IsFinite(f: shape.Distance))
            .OrderBy(keySelector: static shape => MathF.Abs(x: shape.Distance))
            .ThenBy(keySelector: static shape => shape.Name, comparer: StringComparer.Ordinal)
            .Take(count: count)];
    }

    private enum SampleKind {
        Off,
        Turned,
        Shaded,
        Rough,
        Folded,
        Missing,
    }
    private readonly record struct Sample(SampleKind Kind, Vector3 Position, float Severity, float Value) {
        public Vector3 Facing { get; init; }
        public Vector3 Gradient { get; init; }
    }
    // The triangles that hold an edge: how many, and the first two.
    private readonly record struct Held(int Count, int First, int Second) {
        public Held With(int triangle) => new(Count: (Count + 1), First: First, Second: ((Count == 1) ? triangle : Second));
    }
}
