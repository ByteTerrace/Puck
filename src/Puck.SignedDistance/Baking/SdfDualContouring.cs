using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SignedDistance.Baking;

/// <summary>
/// A surface extracted from an <see cref="ISdfContourLattice"/>: one vertex per surface patch of each cell the surface crosses,
/// and one quad per sign-changing lattice edge joining the vertices of the four cells around it. Positions and normals
/// are world space, placed in doubles and rounded once to single precision; quads list four vertex indices, wound
/// counter-clockwise seen from outside.
/// </summary>
internal sealed class SdfSurface {
    public required Memory<float> Normals { get; init; }
    public required Memory<float> Positions { get; init; }
    public int QuadCount => (Quads.Length / 4);
    public required Memory<int> Quads { get; init; }
    // Per quad, the lattice corner at the outside end of the sign-changing edge the quad crosses: the field there is
    // nearest the surface the edge crosses, so its winning shape is that surface's, where the inside end of a shell thinner
    // than a cell can lie in the shape beneath.
    public required Memory<long> QuadCorners { get; init; }
    // Per quad, the lattice edge it crosses as a signed axis (SdfContourFacing): the direction from the edge's inside
    // sample to its outside one, which every triangle of the quad faces along.
    public required Memory<sbyte> QuadAxes { get; init; }
    // Per vertex, three components: the way the lattice says its patch faces (SdfContourFacing.Patch), a merged vertex's
    // the sum of its fine vertices'.
    public required Memory<float> Patches { get; init; }
    // Per vertex, whether it lies on a crease or corner of the surface (Place's feature): empty where no vertex does.
    public Memory<bool> Features { get; init; }
    // Per vertex, whether its crossings' tangent planes drew it away from their mean (Place), as to a crease or to the
    // point the planes of a face rounded within its cell share, or it merges a refined cell's fine vertices, which
    // interpolate that cell's coarse corners (Merge): a place no crossing pins to the surface. Empty where none is.
    public Memory<bool> Solved { get; init; }
    // Per vertex, whether it lies inside its cell beside a sharp crease past it or marks the line of a closing gap.
    public Memory<sbyte> Beside { get; init; }
    public int VertexCount => (Positions.Length / 3);
}
/// <summary>A lattice's cells along each axis and its corners' signs: what a cell's surface patches are read from
/// (<see cref="SdfDualContouring.PatchesAt"/>). A corner is named by a key the lattice chooses (<see cref="Corner"/>), which
/// its <see cref="Inside"/> reads.</summary>
internal interface ISdfCornerSigns {
    int CellsX { get; }
    int CellsY { get; }
    int CellsZ { get; }
    long Corner(int x, int y, int z);
    bool Inside(long corner);
}
/// <summary>The sampled lattice a surface is contoured from (<see cref="SdfDualContouring"/>): cells along each axis, each
/// corner's sign and value, and the field's normal at any point inside it. Values need only a consistent scale, since a
/// crossing is the ratio of two of them.</summary>
internal interface ISdfContourLattice : ISdfCornerSigns {
    SdfGeometryPackets? Geometry => null;
    // Names the step the extraction runs, for a run that reports where its longest stretch fell
    // (SdfContourExtraction.LongestPhase); a diagnostic nothing extracted reads.
    void Phase(string phase);
    // The owner the contour's rented scratch is charged to for as long as the contour holds it, or null for unmetered
    // offline work. Every rental of the extraction goes through it, so a bake's account sees the contour's workspace.
    IAllocationObserver? Workspace { get; }
    // The native allocator the contour's lists and tables come from, so a background bake's largest scratch never reaches
    // the collector, or null for offline work, whose scratch is rented from RentedArrays.
    IAllocator? Allocator { get; }
    double Value(int x, int y, int z);
    double Crossing(int x, int y, int z, int axis, int length, out int index);
    (double X, double Y, double Z) World(double x, double y, double z);
    bool TryNormal(double x, double y, double z, out double nx, out double ny, out double nz);
    // The unit normal of a crossing on its searched edge or displaced by sheet closure.
    bool TryCrossingNormal(int index, double wx, double wy, double wz, out double nx, out double ny, out double nz);
    // How far past its cell, in cells, a sharp feature its patch's tangent planes all meet at may lie: a feature whose
    // crossings this cell sees and its neighbour, which holds it, does not. A straight one keeps its vertex there, a curved
    // convex crease moves onto the neighbour's vertex (SdfDualContouring.HandOff). Zero clamps every vertex into
    // its cell. Only a lattice whose crossings lie on the surface can distinguish a feature from planes that meet off it.
    double FeatureReach { get; }
    // Each axis's cell size when they differ, or null for a cubic lattice, whose normals need no rescaling.
    (double X, double Y, double Z)? CellExtent { get; }
    // Whether a vertex's normal is the mean of its crossings' normals, which a lattice that measures the field's gradient
    // where each edge crosses the surface reads on the surface itself, rather than the field's gradient at the vertex
    // (TryNormal), which a lattice interpolates from samples off the surface: near a sharp edge or across a sheet thinner
    // than a cell, those samples' gradients point at the other face.
    bool CrossingNormals { get; }
    // Every sign-changing edge a vertex is placed by, distinct and ascending by key: its start corner (Corner), its axis
    // and whether it is a coarse cell long (SdfSampledLattice's CrossingKey).
    ReadOnlySpan<long> CrossingKeys { get; }
    // Cells that contour whole, by ascending index in the coarse lattice (x fastest). Each carries its eight
    // corner signs from the crossing pass, in the same order as the fine cells.
    ReadOnlySpan<(int Index, byte Mask)> CrossedCoarseCells { get; }
    // The lattice coordinates of a corner (Corner).
    (int X, int Y, int Z) Coordinates(long corner);
    // Fine cells along each axis of a coarse cell: one along every axis for a lattice contoured at one resolution, at
    // least two for a refined one (ISdfRefinedContourLattice), whose cells along each axis are a multiple of it. Read
    // here rather than through the refined interface, so a struct lattice a generic contour reads is never boxed.
    SdfLatticeAxes Refinement { get; }
    // Whether a refined coarse cell's fine samples were measured; every cell of a lattice contoured at one resolution
    // is. A refined cell that was not merges the fine vertices of each connected piece of its surface into one, so it
    // adds no detail its coarse corners lack.
    bool Measured(int x, int y, int z);
}
/// <summary>A lattice contoured at two resolutions (<see cref="SdfDualContouring.ExtractRefined"/>): its cells are fine
/// cells, <see cref="ISdfContourLattice.Refinement"/> to a coarse cell along each axis, and a coarse cell that is not
/// <see cref="Refined"/> contours whole, from its eight coarse corners.</summary>
internal interface ISdfRefinedContourLattice : ISdfContourLattice {
    // Crossed fine cells, ordered by coarse z/y/x then fine z/y/x. Corner is the low sample's linear index,
    // with CellsX + 1 and CellsY + 1 sample strides; Mask holds the eight signs after sheet closure.
    ReadOnlySpan<SdfCrossedCell> CrossedFineCells { get; }
    // Whether the coarse cell at coarse coordinates (x, y, z) contours its fine cells. Every fine sample on the faces of
    // a cell that is not refined must be the multilinear interpolation of that cell's coarse corners, so a measured fine
    // sample lies only on refined cells.
    bool Refined(int x, int y, int z);
    // A measured coarse cell's stride: the fine cells along each axis each of its own cells spans, a power of two dividing
    // Refinement. A cell of stride one keeps its fine vertices; one of a larger stride merges the fine vertices of each
    // connected piece of its surface inside each of its own cells into one, as an unmeasured refined cell merges its whole
    // cell's.
    SdfLatticeAxes Stride(int x, int y, int z);
    bool HasClosingBlocks { get; }
    bool TryClosingBlock(int x, int y, int z, out (int X, int Y, int Z, SdfLatticeAxes Size) block);
}
internal readonly record struct SdfCrossedCell(long Corner, byte Mask);
/// <summary>
/// Extracts a <see cref="SdfSurface"/> by manifold dual contouring: a vertex per surface patch of a cell, and one quad
/// per sign-changing lattice edge joining the patch vertices of the four cells around it. A cell's patches are the
/// connected pieces of the marching-cubes surface inside it, so a cell two sheets cross, as a plate about a cell thick
/// crosses its cells, holds one vertex for each sheet. A patch is found from corner signs alone: the sign-changing cube
/// edges are joined by the segments that marching squares draws across each cube face, and an ambiguous face, whose
/// diagonal corners agree, is cut so that it separates its inside corners, unless the cells on both sides of it would
/// each hold its two segments in one patch, where it separates its outside corners instead (TopologyAt). The rule reads
/// nothing but the two cells' signs, so both cells agree on it and the mesh has no crack.
/// <para>The quads are manifold at each resolution: no edge is shared by more than two. A mesh edge joins the patch
/// vertices of two cells that share a face, and the quads that hold it are those of the face's sign-changing edges whose
/// segments run between those two patches. A face with two sign-changing edges has one segment, so its edge has two
/// quads. An ambiguous face has two segments, and its four quads would join one pair of vertices only where each cell
/// holds both segments in one patch; that face is cut the other way, so each segment joins patches of its own.
/// TopologyAt enforces this where the quads are made. Settle moves vertices without changing a quad, and the finished
/// contour's weld refuses any weld that breaks the link condition (<see cref="SdfContour.Weld"/>). Two places are not
/// covered by the rule: a quad where a refined cell meets one contoured whole borrows the whole cell's nearest patch,
/// and Merge collapses each connected piece of a merging block to one vertex.</para>
/// <para>Each sign-changing edge of a patch contributes its lattice's refined zero crossing and the field's gradient
/// there; the patch's vertex is the point nearest, in the least-squares sense, to every such tangent plane, drawn weakly
/// toward the crossings' mean so a flat or single-edge patch stays determined, and clamped into the cell. The vertex's
/// normal is the field's gradient at the vertex. Placing a vertex costs six evaluations per crossing, which keeps sharp
/// edges and thin features that a mean of the crossings rounds off.</para>
/// </summary>
internal static partial class SdfDualContouring {
    // The most patches one cell holds: the four inside corners of an alternating cell are each cut off alone.
    private const int MaximumPatches = 4;
    // How near, in cells, every tangent plane of a patch must pass to a point past its cell for the point to count as a
    // sharp feature the vertex keeps (Place, ISdfContourLattice.FeatureReach).
    private const double FeatureResidual = 0.01;
    // How near, in cells, a convex crease past a cell lies for the cell to keep it where its in-cell point lies within
    // NearPlane of both faces (Place): its vertex already lies on the crease, at the cell's face.
    private const double TouchedCrease = 0.05;
    // The mean-point bias a feature past its cell is solved with (Place): small enough to leave the planes it meets, large
    // enough to fix the point along their common null space.
    private const double FeatureBias = 1.0e-4;
    // The mean-point bias a vertex is first solved with (Place): it keeps a flat or single-edge patch's point determined.
    private const double MeanBias = 0.05;
    // How near, in cells, a crossing's tangent plane passes to a vertex for the vertex to take its normal (NearNormal).
    private const double NearPlane = 0.1;
    // How near, in fine cells, a merged piece's crossing planes pass to its feature point, root mean square (MergedFeature).
    private const double MergedResidual = 0.05;
    // The cosine within which every crossing of a flat patch faces its first (fifteen degrees).
    private const double FlatCosine = 0.966;
    // The cosine of the least turn between two crossings' planes that makes their meeting line a crease (thirty degrees);
    // planes that turn less (a curved face's) meet along a line far from the surface.
    private const double CreaseCosine = 0.866;
    // How far, in cells, a vertex lies from its crossings' mean for the contour to record it as placed by its planes
    // (SdfSurface.Solved).
    private const double SolvedDrift = 0.05;
    // The passes Settle makes over a contour's quads: a vertex returned for one quad can leave a neighbouring quad, which
    // faced out about the vertex's placed point, to settle in the next.
    private const int SettleRounds = 4;
    // The quads one fork of Settle's facing tests holds, and the pieces one fork of Merge places, so the steps that fork
    // them (SdfContourExtraction) stop between forks: a chunk run on its caller alone, where no helper stands idle, takes
    // a few hundred microseconds, which a cold bake's units measured as up to tens of milliseconds at four times these.
    // Their fewest a partition holds, so a chunk forks about sixteen partitions and a small contour runs as one.
    private const int FacingChunk = 4096;
    private const int LeastFacingRun = 256;
    private const int PieceChunk = 64;
    private const int LeastPieceRun = 4;
    // The cells a step places a vertex in (Place, a costly placement each) before it reaches a resume point, and the
    // items (vertices, edges, pieces, quads, each a few lookups) a step of a cheap serial pass takes before one, so a
    // resume point lies at most about a hundred microseconds into a phase's outer loop.
    private const int ResumeCells = 16;
    private const int ResumeItems = 128;
    // How far, in cells, a vertex no feature pins keeps from a face of its cell its patch crosses (Clear): past the
    // rounding of a placed vertex, short of what a crease a cell's face cuts would show as a bevel.
    private const double CrossedClear = 0.05;
    // Six values per recorded crossing in world space: unit normal (nx, ny, nz) and surface point (wx, wy, wz).
    private const int PlaneStride = 6;
    // Frobenius regularization and bounds for fitting a curved crease face as a quadratic Monge height patch.
    private const double CurvatureBias = 1.0e-4;
    private const double CurvedResidual = 0.012;
    private const double MaxPatchCurvature = 0.5;
    private const double MaxSlopeResidual = 0.12;

    // The twelve edges of a cell as corner-offset pairs, each offset packed as x | y << 1 | z << 2.
    private static readonly (int A, int B)[] CellEdges = [
        (0, 1), (2, 3), (4, 5), (6, 7),
        (0, 2), (1, 3), (4, 6), (5, 7),
        (0, 4), (1, 5), (2, 6), (3, 7),
    ];
    // For every cell topology (Topology: a corner-sign mask in the low eight bits, a bit per cube face above them), the
    // patch each cube edge belongs to (-1 for an edge that does not change sign), and the inverse edge mask of each patch.
    // Patches are numbered by their lowest edge, so the numbering is the same on every machine.
    private static readonly sbyte[][] PatchOfEdge = new sbyte[Topologies][];
    private readonly record struct CellPatch(ushort Edges, (double X, double Y, double Z) Facing);
    private static readonly CellPatch[][] EdgesOfPatch = new CellPatch[Topologies][];
    // Per corner-sign mask, its ambiguous faces, one bit per face (FaceBit): faces whose diagonal corners agree.
    private static readonly byte[] AmbiguousFaces = new byte[256];
    // Per corner-sign mask, its faces whose two segments one patch holds (Doubled).
    private static readonly byte[] DoubledFaces = new byte[256];
    private const int Topologies = (256 << 6);

    static SdfDualContouring() {
        for (var mask = 0; (mask < 256); mask++) {
            AmbiguousFaces[mask] = Ambiguous(mask: mask);
        }
        // Topologies are filled in ascending order, and a face bit on a face that is not ambiguous changes nothing, so such
        // a topology shares the table of the one without it, which is lower and already filled.
        for (var topology = 0; (topology < Topologies); topology++) {
            var mask = (topology & 0xFF);
            var faces = ((topology >> 8) & AmbiguousFaces[mask]);

            (PatchOfEdge[topology], EdgesOfPatch[topology]) = ((faces == (topology >> 8)) ? Patches(faces: faces, mask: mask) : (PatchOfEdge[(mask | (faces << 8))], EdgesOfPatch[(mask | (faces << 8))]));
        }
        for (var mask = 0; (mask < 256); mask++) {
            DoubledFaces[mask] = Doubled(mask: mask);
        }
    }

    /// <summary>Extracts the surface of a lattice contoured at one resolution, as steps (<see cref="SdfContourExtraction"/>):
    /// it yields at each resume point, every few dozen cells as it places their vertices and every few thousand edges or
    /// quads as it joins and settles them, and leaves the surface in <paramref name="extracted"/> once it ends.</summary>
    /// <typeparam name="TLattice">The lattice's type.</typeparam>
    /// <param name="grid">The lattice to contour.</param>
    /// <param name="extracted">Takes the surface once the steps end.</param>
    /// <param name="products">The owner of the surface's planes, or <see langword="null"/> for managed planes.</param>
    /// <param name="helpersIdle">Whether other threads would test quads' facing beside the caller now, asked before each
    /// fork, or <see langword="null"/> to ask whether the runtime's thread pool has work queued. The surface is the same
    /// whatever it answers.</param>
    /// <returns>The steps, each run by one MoveNext; what each yields means nothing.</returns>
    public static IEnumerable<bool> Extract<TLattice>(TLattice grid, StrongBox<SdfSurface?> extracted, RentedScope? products = null, Func<bool>? helpersIdle = null) where TLattice : ISdfContourLattice {
        var cellsX = grid.CellsX;
        var cellsY = grid.CellsY;
        var cellsZ = grid.CellsZ;
        var cellCount = grid.CrossedCoarseCells.Length;
        // Per crossed cell, by its index, its topology (TopologyAt) and its first vertex: its patches' vertices follow
        // one another in patch order.
        using var cellVertices = new OwnedLongMap<(ushort Topology, int Vertex)>(allocator: grid.Allocator, capacity: cellCount, observer: grid.Workspace);
        using var positions = new OwnedBuffer<double>(allocator: grid.Allocator, observer: grid.Workspace);
        using var normals = new OwnedBuffer<double>(allocator: grid.Allocator, observer: grid.Workspace);
        using var features = new OwnedBuffer<bool>(allocator: grid.Allocator, observer: grid.Workspace);
        using var solveds = new OwnedBuffer<bool>(allocator: grid.Allocator, observer: grid.Workspace);
        using var besides = new OwnedBuffer<sbyte>(allocator: grid.Allocator, observer: grid.Workspace);
        // Per vertex, its crossings' mean in world space, where Settle returns a vertex whose quads cannot face out.
        using var anchors = new OwnedBuffer<double>(allocator: grid.Allocator, observer: grid.Workspace);
        // Per vertex, the way the lattice says its patch faces (SdfContourFacing.Patch).
        using var patches = new OwnedBuffer<double>(allocator: grid.Allocator, observer: grid.Workspace);
        // Per vertex whose crease lies past its cell, the crease's point in lattice coordinates (HandOff).
        using var handoffs = new OwnedBuffer<(int Vertex, double X, double Y, double Z)>(allocator: grid.Allocator, observer: grid.Workspace);

        // Coarse and refined cells use one placement order, packet layout, and CPU fallbacks.
        using (var cells = new OwnedBuffer<VertexCell>(grid.Allocator, grid.Workspace))
        using (var owners = new OwnedBuffer<int>(grid.Allocator, grid.Workspace))
        using (var starts = new OwnedBuffer<int>(grid.Allocator, grid.Workspace))
        using (var ends = new OwnedBuffer<int>(grid.Allocator, grid.Workspace))
        using (var planes = new OwnedBuffer<double>(grid.Allocator, grid.Workspace)) {
            var vertices = 0;
            for (var at = 0; at < cellCount; at++) {
                if ((at & (ResumeItems - 1)) == ResumeItems - 1) { yield return false; }
                var (cell, mask) = grid.CrossedCoarseCells[at];
                var (x, y, z) = (cell % cellsX, (cell / cellsX) % cellsY, cell / (cellsX * cellsY));
                var topology = DoubledFaces[mask] == 0 ? (ushort)mask :
                    (ushort)TopologyAt(grid, mask, x, y, z, SdfLatticeAxes.One, Inward(x, y, z, cellsX, cellsY, cellsZ));
                cellVertices.Add(cell, (topology, vertices));
                cells.Add(new(topology, 0, -1, x, y, z, SdfLatticeAxes.One, vertices));
                vertices += EdgesOfPatch[topology].Length;
            }
            var placement = new VertexPlacement<TLattice>(grid, cells, vertices, positions, normals, anchors, patches,
                owners, starts, ends, features, solveds, besides, planes, handoffs);
            foreach (var _ in placement.Prepare()) { yield return false; }
            foreach (var _ in placement.Place()) { yield return false; }
        }

        HandOff(besides: besides.GetSpan(), features: features.GetSpan(), grid: grid, handoffs: handoffs.GetSpan(), positions: positions.GetSpan(), solveds: solveds.GetSpan(), target: (x, y, z) => {
            var (tx, ty, tz) = (((int)Math.Floor(x)), ((int)Math.Floor(y)), ((int)Math.Floor(z)));

            if ((tx < 0) || (ty < 0) || (tz < 0) || (tx >= cellsX) || (ty >= cellsY) || (tz >= cellsZ)) {
                return -1;
            }

            return ((cellVertices.TryGetValue(key: (tx + (cellsX * (ty + (cellsY * tz)))), value: out var crossed) && (EdgesOfPatch[crossed.Topology].Length == 1)) ? crossed.Vertex : -1);
        });

        var connected = new StrongBox<(Memory<int> Quads, Memory<long> QuadCorners, Memory<sbyte> QuadAxes)>();

        foreach (var _ in Connect(cellVertices: cellVertices, connected: connected, grid: grid, products: products)) { yield return false; }

        var (quads, quadCorners, quadAxes) = connected.Value;

        foreach (var _ in Finish(grid, products, positions, normals, anchors, patches, features, solveds, besides,
            quads, quadCorners, quadAxes, helpersIdle, extracted)) { yield return false; }
    }

    private static IEnumerable<bool> Finish<TLattice>(TLattice grid, RentedScope? products,
        OwnedBuffer<double> positions, OwnedBuffer<double> normals, OwnedBuffer<double> anchors, OwnedBuffer<double> patches,
        OwnedBuffer<bool> features, OwnedBuffer<bool> solveds, OwnedBuffer<sbyte> besides, Memory<int> quads,
        Memory<long> quadCorners, Memory<sbyte> quadAxes, Func<bool>? helpersIdle, StrongBox<SdfSurface?> extracted) where TLattice : ISdfContourLattice {
        foreach (var _ in Settle(allocator: grid.Allocator, anchors: anchors.Memory, axes: quadAxes, besides: besides.Memory, features: features.Memory, helpersIdle: helpersIdle, normals: (grid.CrossingNormals ? normals : null), patches: patches, positions: positions, quads: quads, solveds: solveds.Memory, workspace: grid.Workspace)) { yield return false; }

        var besideCopy = RentedScope.Copy<sbyte>(products, besides.GetSpan());
        var featureCopy = RentedScope.Copy<bool>(products, features.GetSpan());
        var solvedCopy = RentedScope.Copy<bool>(products, solveds.GetSpan());
        var narrowedNormals = Narrowed(products: products, values: normals.GetSpan());

        yield return false;

        var narrowedPatches = Narrowed(products: products, values: patches.GetSpan());

        yield return false;

        extracted.Value = new SdfSurface {
            Beside = besideCopy,
            Features = featureCopy,
            Solved = solvedCopy,
            Normals = narrowedNormals,
            Patches = narrowedPatches,
            Positions = Narrowed(products: products, values: positions.GetSpan()),
            QuadAxes = quadAxes,
            QuadCorners = quadCorners,
            Quads = quads,
        };
    }

    /// <summary>
    /// Extracts the surface of a lattice contoured at two resolutions: a refined coarse cell places a vertex per patch
    /// of each fine cell the surface crosses, and any other coarse cell places one per patch of its own eight corners,
    /// as <see cref="Extract"/> does at the coarse spacing. A quad joins the four cells around each sign-changing edge,
    /// the coarse edge where all four contour whole and each fine edge where any is refined; a cell that contours whole
    /// lends the vertex of the patch the fine edge's coarse edge belongs to, or, for a fine edge inside one of its faces,
    /// of the patch whose crossing on that face lies nearest. Where two of the four cells are one coarse cell, the quad
    /// is a triangle, listed with its last vertex twice. The mesh has no crack where the resolution changes, since every
    /// fine edge on a whole cell's face reads the samples that cell's corners interpolate.
    /// <para>It runs as steps (<see cref="SdfContourExtraction"/>), yielding at each resume point: every few dozen cells as
    /// it numbers them, between the forks that place a thousand cells' vertices or merge a few hundred pieces, and every
    /// few thousand edges, vertices or quads of each serial pass, and leaves the surface in <paramref name="extracted"/>
    /// once it ends.</para>
    /// </summary>
    /// <typeparam name="TLattice">The lattice's type.</typeparam>
    /// <param name="grid">The lattice to contour.</param>
    /// <param name="extracted">Takes the surface once the steps end.</param>
    /// <param name="products">The owner of the surface's planes, or <see langword="null"/> for managed planes.</param>
    /// <returns>The steps, each run by one MoveNext; what each yields means nothing.</returns>
    /// <param name="helpersIdle">Whether other threads would place vertices, merge pieces or test quads' facing beside the
    /// caller now, asked before each such fork, or <see langword="null"/> to ask whether the runtime's thread pool has work
    /// queued. The surface is the same whatever it answers.</param>
    public static IEnumerable<bool> ExtractRefined<TLattice>(TLattice grid, StrongBox<SdfSurface?> extracted, RentedScope? products = null, Func<bool>? helpersIdle = null) where TLattice : ISdfRefinedContourLattice {
        var factor = grid.Refinement;
        var (cellsX, cellsY, cellsZ) = (grid.CellsX, grid.CellsY, grid.CellsZ);
        var (coarseX, coarseY, coarseZ) = ((cellsX / factor.X), (cellsY / factor.Y), (cellsZ / factor.Z));
        var cells = new SdfLatticeAxes(X: cellsX, Y: cellsY, Z: cellsZ);
        var coarse = new SdfLatticeAxes(X: coarseX, Y: coarseY, Z: coarseZ);
        var coarseCount = ((coarseX * coarseY) * coarseZ);
        // The workspace is the scope's, released once the merged surface, which the result owns, is built.
        using var scope = new RentedScope(allocator: grid.Allocator, owner: grid.Workspace);
        var crossedCount = grid.CrossedFineCells.Length;
        var crossedCoarseCount = grid.CrossedCoarseCells.Length;
        // Per crossed coarse cell that contours whole, by its coarse index, its topology (TopologyAt) and its first vertex.
        using var coarseCells = new OwnedLongMap<(ushort Topology, int Vertex)>(allocator: grid.Allocator, capacity: crossedCoarseCount, observer: grid.Workspace);
        // Per crossed fine cell, by its fine key, its topology (Topology) and its first vertex.
        using var fineCells = new OwnedLongMap<(ushort Topology, int Vertex)>(allocator: grid.Allocator, capacity: crossedCount, observer: grid.Workspace);
        // Every crossed fine cell places at least one vertex, and few place more, so the lists start near their final size
        // rather than growing by doubling from empty, which rents and returns an array at each step.
        var vertexEstimate = (crossedCount + (crossedCount / 4) + 64);
        using var positions = new OwnedBuffer<double>(allocator: grid.Allocator, capacity: (3 * vertexEstimate), observer: grid.Workspace);
        using var normals = new OwnedBuffer<double>(allocator: grid.Allocator, capacity: (3 * vertexEstimate), observer: grid.Workspace);
        // Per vertex, the block whose fine vertices it merges with (OwnerOf, Block), or -1.
        using var owners = new OwnedBuffer<int>(allocator: grid.Allocator, capacity: vertexEstimate, observer: grid.Workspace);
        // Per merging block, its low corner in fine lattice coordinates and its fine cells along each axis: an unmeasured
        // refined coarse cell, numbered by its coarse index, then the stride cells of measured cells of a stride past one,
        // numbered after the coarse cells as they are first met.
        using var strideBlocks = new OwnedLongMap<int>(allocator: grid.Allocator, observer: grid.Workspace);
        var blocks = scope.RentList<(int X, int Y, int Z, SdfLatticeAxes Size)>();
        using var features = new OwnedBuffer<bool>(allocator: grid.Allocator, capacity: vertexEstimate, observer: grid.Workspace);
        using var solveds = new OwnedBuffer<bool>(allocator: grid.Allocator, capacity: vertexEstimate, observer: grid.Workspace);
        using var besides = new OwnedBuffer<sbyte>(allocator: grid.Allocator, capacity: vertexEstimate, observer: grid.Workspace);
        // Per vertex, its crossings' mean in world space (Settle).
        using var anchors = new OwnedBuffer<double>(allocator: grid.Allocator, capacity: (3 * vertexEstimate), observer: grid.Workspace);
        // Per vertex, the way the lattice says its patch faces (SdfContourFacing.Patch).
        using var patches = new OwnedBuffer<double>(allocator: grid.Allocator, capacity: (3 * vertexEstimate), observer: grid.Workspace);
        // Every merged fine vertex's crossings' normals and surface points in world space (Place's worldPlanes), back to back
        // in vertex order, and per vertex where its crossings start and end there: -1 for a vertex that records none.
        using var planeData = new OwnedBuffer<double>(allocator: grid.Allocator, capacity: (grid.CrossingNormals ? ((2 * PlaneStride) * vertexEstimate) : 0), observer: grid.Workspace);
        using var planeStarts = new OwnedBuffer<int>(allocator: grid.Allocator, capacity: vertexEstimate, observer: grid.Workspace);
        using var planeEnds = new OwnedBuffer<int>(allocator: grid.Allocator, capacity: vertexEstimate, observer: grid.Workspace);
        // Per vertex whose crease lies past its cell, the crease's point in fine lattice coordinates (HandOff).
        using var handoffs = new OwnedBuffer<(int Vertex, double X, double Y, double Z)>(allocator: grid.Allocator, observer: grid.Workspace);

        long FineKey(int x, int y, int z) => (x + (((long)cellsX) * (y + (((long)cellsY) * z))));
        int CoarseIndex(int x, int y, int z) => BoxCells3.Flatten(x: x, y: y, z: z, width: coarseX, height: coarseY);
        // Only doubled faces can change the topology selected by the corner signs. Inspect those
        // neighbours for matching resolution before testing their signs (TopologyAt).
        int Topology(int mask, int x, int y, int z, SdfLatticeAxes stride) {
            if (DoubledFaces[mask] == 0) { return mask; }
            var faces = DoubledFaces[mask] & Inward(x / stride.X, y / stride.Y, z / stride.Z, cellsX / stride.X, cellsY / stride.Y, cellsZ / stride.Z);
            Span<int> at = [x, y, z];

            for (var axis = 0; (axis < 3); axis++) {
                for (var side = 0; (side < 2); side++) {
                    var bit = FaceBit(axis: axis, side: side);

                    if ((faces & bit) == 0) { continue; }

                    var step = ((side == 0) ? -stride[axis] : stride[axis]);

                    at[axis] += step;
                    if (grid.Refined(x: (at[0] / factor.X), y: (at[1] / factor.Y), z: (at[2] / factor.Z)) != (stride == SdfLatticeAxes.One)) { faces &= ~bit; }
                    at[axis] -= step;
                }
            }

            return TopologyAt(grid, mask, x, y, z, stride, faces);
        }
        // Every cell the surface crosses, in the order its vertices are numbered (coarse cells by z, y and x, a refined
        // cell's crossed fine cells in their order), with its topology (TopologyAt) and first vertex: the numbering is cheap
        // and serial (OwnerOf numbers blocks as they are first met), and the placing, the costly part, follows it apart
        // (VertexPlacement).
        using var vertexCells = new OwnedBuffer<VertexCell>(allocator: grid.Allocator, capacity: (crossedCount + 64), observer: grid.Workspace);
        var vertexCount = 0;
        var merges = false;

        void AddVertices(int topology, int owner, int x, int y, int z, SdfLatticeAxes stride) {
            merges |= owner >= 0;
            vertexCells.Add(item: new VertexCell(DevicePatches: 0, First: vertexCount, Owner: owner, Stride: stride, Topology: ((ushort)topology), X: x, Y: y, Z: z));
            vertexCount += EdgesOfPatch[topology].Length;
        }

        // The crossing stage found every cell a vertex is placed in: the crossed coarse cells that contour whole and the
        // crossed fine cells of refined ones, each list in coarse index order and no coarse cell in both. Merged, they
        // number the vertices in coarse index order, a refined cell's crossed fine cells in their own order, as a walk
        // over every coarse cell would. Each step numbers up to `most` coarse cells (a whole cell, or a refined one's
        // crossed fine cells), from where the last stopped, and answers whether any are left.
        var (nextCoarse, nextCrossed) = (0, 0);

        bool NumberCells(int most) {
            var crossed = grid.CrossedFineCells;
            var crossedCoarse = grid.CrossedCoarseCells;

            for (var numbered = 0; ((numbered < most) && ((nextCoarse < crossedCoarse.Length) || (nextCrossed < crossed.Length))); numbered++) {
                var refinedAt = int.MaxValue;

                if (nextCrossed < crossed.Length) {
                    var (fx, fy, fz) = grid.Coordinates(crossed[nextCrossed].Corner);

                    refinedAt = CoarseIndex(x: (fx / factor.X), y: (fy / factor.Y), z: (fz / factor.Z));
                }
                if ((nextCoarse < crossedCoarse.Length) && (crossedCoarse[nextCoarse].Index < refinedAt)) {
                    var (index, mask) = crossedCoarse[nextCoarse++];
                    var (cx, cy, cz) = ((index % coarseX), ((index / coarseX) % coarseY), (index / (coarseX * coarseY)));
                    var topology = Topology(mask, cx * factor.X, cy * factor.Y, cz * factor.Z, factor);

                    coarseCells.Add(key: index, value: (((ushort)topology), vertexCount));
                    AddVertices(owner: ClosingOwner(cx, cy, cz), stride: factor, topology: topology, x: (cx * factor.X), y: (cy * factor.Y), z: (cz * factor.Z));
                    continue;
                }

                var (hx, hy, hz) = ((refinedAt % coarseX), ((refinedAt / coarseX) % coarseY), (refinedAt / (coarseX * coarseY)));

                for (; (nextCrossed < crossed.Length); nextCrossed++) {
                    var crossedCell = crossed[nextCrossed];
                    var (fx, fy, fz) = grid.Coordinates(crossedCell.Corner);

                    if (((fx / factor.X) != hx) || ((fy / factor.Y) != hy) || ((fz / factor.Z) != hz)) { break; }
                    var key = FineKey(x: fx, y: fy, z: fz);
                    var topology = Topology(crossedCell.Mask, fx, fy, fz, SdfLatticeAxes.One);

                    fineCells.Add(key: key, value: (((ushort)topology), vertexCount));
                    AddVertices(owner: OwnerOf(cx: hx, cy: hy, cz: hz, fx: fx, fy: fy, fz: fz, index: refinedAt), stride: SdfLatticeAxes.One, topology: topology, x: fx, y: fy, z: fz);
                }
            }

            return ((nextCoarse < crossedCoarse.Length) || (nextCrossed < crossed.Length));
        }

        grid.Phase(phase: "refined-number");
        while (NumberCells(most: ResumeCells)) { yield return false; }

        grid.Phase(phase: "refined-place-setup");
        {
            var placement = new VertexPlacement<TLattice>(anchors: anchors, besides: besides, cells: vertexCells, features: features, grid: grid, handoffs: handoffs, normals: normals, owners: owners, patches: patches, planeData: planeData, planeEnds: planeEnds, planeStarts: planeStarts, positions: positions, solveds: solveds, vertices: vertexCount);
            foreach (var _ in placement.Prepare()) { yield return false; }
            grid.Phase(phase: "refined-place");
            foreach (var _ in placement.Place()) { yield return false; }
        }

        // The block a fine vertex of refined coarse cell (cx, cy, cz) at fine cell (fx, fy, fz) merges into: none in a
        // measured cell of stride one, its stride cell in a measured cell of a larger stride, the whole coarse cell in an
        // unmeasured one.
        int OwnerOf(int cx, int cy, int cz, int fx, int fy, int fz, int index) {
            var cap = ClosingOwner(cx, cy, cz);
            if (cap >= 0) { return cap; }
            if (!grid.Measured(x: cx, y: cy, z: cz)) { return index; }

            var size = grid.Stride(x: cx, y: cy, z: cz);

            if (size == SdfLatticeAxes.One) { return -1; }

            var (bx, by, bz) = (((fx / size.X) * size.X), ((fy / size.Y) * size.Y), ((fz / size.Z) * size.Z));
            return BlockOwner(bx, by, bz, size);
        }
        // The same owner spans whole coarse cells and refined transition cells. Pieces
        // unions connected patches only, so the detailed rim keeps all its original edges.
        int ClosingOwner(int x, int y, int z) {
            if (!grid.HasClosingBlocks || !grid.TryClosingBlock(x, y, z, out var block)) { return -1; }
            return BlockOwner(block.X * factor.X, block.Y * factor.Y, block.Z * factor.Z,
                new SdfLatticeAxes(block.Size.X * factor.X, block.Size.Y * factor.Y, block.Size.Z * factor.Z));
        }
        int BlockOwner(int bx, int by, int bz, SdfLatticeAxes size) {
            var key = FineKey(x: bx, y: by, z: bz);

            if (!strideBlocks.TryGetValue(key: key, value: out var owner)) {
                owner = (coarseCount + blocks.Length);
                strideBlocks.Add(key: key, value: owner);
                blocks.Add(item: (bx, by, bz, size));
            }

            return owner;
        }
        // The block an owner names (OwnerOf): its low corner in fine lattice coordinates and its fine cells a side.
        (int X, int Y, int Z, SdfLatticeAxes Size) Block(int owner) {
            if (owner >= coarseCount) { return blocks[(owner - coarseCount)]; }

            var (bx, by, bz) = ((owner % coarseX), ((owner / coarseX) % coarseY), (owner / (coarseX * coarseY)));

            return ((bx * factor.X), (by * factor.Y), (bz * factor.Z), factor);
        }

        // The vertex of the single-patch cell holding a point in fine lattice coordinates, at the resolution that cell
        // contours at, or -1.
        int CellVertex(double x, double y, double z) {
            var (fx, fy, fz) = (((int)Math.Floor(x)), ((int)Math.Floor(y)), ((int)Math.Floor(z)));

            if ((fx < 0) || (fy < 0) || (fz < 0) || (fx >= cellsX) || (fy >= cellsY) || (fz >= cellsZ)) {
                return -1;
            }

            var (cx, cy, cz) = ((fx / factor.X), (fy / factor.Y), (fz / factor.Z));

            if (!grid.Refined(x: cx, y: cy, z: cz)) {
                return ((coarseCells.TryGetValue(key: CoarseIndex(x: cx, y: cy, z: cz), value: out var whole) && (EdgesOfPatch[whole.Topology].Length == 1)) ? whole.Vertex : -1);
            }

            var key = FineKey(x: fx, y: fy, z: fz);

            return ((fineCells.TryGetValue(key: key, value: out var fine) && (EdgesOfPatch[fine.Topology].Length == 1)) ? fine.Vertex : -1);
        }

        // A quad a crossing edge, so the lists start at their final size: grown by doubling from empty, a large surface's
        // lists would hold up to twice their quads, and the old and new arrays both at each step, which the contour's
        // reservation (SdfSampledLattice.ContourWorkspaceBytes) would have to cover.
        var quadEstimate = (grid.CrossingKeys.Length + 64);
        using var quads = new OwnedBuffer<int>(allocator: grid.Allocator, capacity: (4 * quadEstimate), observer: grid.Workspace);
        using var quadCorners = new OwnedBuffer<long>(allocator: grid.Allocator, capacity: quadEstimate, observer: grid.Workspace);
        using var quadAxes = new OwnedBuffer<sbyte>(allocator: grid.Allocator, capacity: quadEstimate, observer: grid.Workspace);

        void Emit(Span<int> around, int axis, bool firstInside, long firstCorner, long secondCorner) {
            // The ring with its repeated neighbours dropped, in order around the edge.
            Span<int> distinct = stackalloc int[4];
            var count = 0;

            for (var corner = 0; (corner < 4); corner++) {
                var vertex = around[(firstInside ? corner : (3 - corner))];

                if ((count == 0) || (distinct[(count - 1)] != vertex)) {
                    distinct[count++] = vertex;
                }
            }
            if ((count > 1) && (distinct[(count - 1)] == distinct[0])) {
                count--;
            }
            // A direct ring still obeys the opposite-corner test of MappedCorners.
            if (count < 3 || (!merges && count == 4 && (distinct[0] == distinct[2] || distinct[1] == distinct[3]))) {
                return;
            }

            quads.Add(item: distinct[0]);
            quads.Add(item: distinct[1]);
            quads.Add(item: distinct[2]);
            quads.Add(item: distinct[((count == 4) ? 3 : 2)]);
            quadCorners.Add(item: (firstInside ? secondCorner : firstCorner));
            quadAxes.Add(item: SdfContourFacing.Axis(axis: axis, rising: firstInside));
        }
        // The patch of a whole cell nearest a point in fine coordinates: among its sign-changing coarse edges on one face
        // (faceAxis, faceSide), or on any face when faceAxis is negative or the face holds none.
        int NearestPatch(int topology, int cx, int cy, int cz, int faceAxis, int faceSide, double px, double py, double pz) {
            var patchOfEdge = PatchOfEdge[topology];
            var best = -1;
            var bestDistance = double.PositiveInfinity;

            for (var pass = 0; (pass < 2) && (best < 0); pass++) {
                for (var edge = 0; (edge < CellEdges.Length); edge++) {
                    if ((patchOfEdge[edge] < 0) || ((pass == 0) && (faceAxis >= 0) && !OnFace(axis: faceAxis, edge: edge, side: faceSide))) {
                        continue;
                    }

                    var (a, b) = CellEdges[edge];
                    var t = Crossing(index: out _, a: a, b: b, grid: grid, stride: factor, x: (cx * factor.X), y: (cy * factor.Y), z: (cz * factor.Z));
                    var (ax, ay, az) = Offset(corner: a);
                    var (bx, by, bz) = Offset(corner: b);
                    var dx = (((cx + ax + (t * (bx - ax))) * factor.X) - px);
                    var dy = (((cy + ay + (t * (by - ay))) * factor.Y) - py);
                    var dz = (((cz + az + (t * (bz - az))) * factor.Z) - pz);
                    var distance = (((dx * dx) + (dy * dy)) + (dz * dz));

                    if (distance < bestDistance) {
                        bestDistance = distance;
                        best = patchOfEdge[edge];
                    }
                }
            }

            return best;
        }

        // The coarse edges all four of whose cells contour whole, from the crossing edges, in the order a walk over every
        // coarse edge meets them (CoarseEdges).
        using var coarseEdges = new OwnedBuffer<long>(allocator: grid.Allocator, observer: grid.Workspace);

        grid.Phase(phase: "refined-coarse-edges");
        foreach (var _ in CoarseEdges(factor: factor, grid: grid, into: coarseEdges)) { yield return false; }

        // Emits the quads of the listed coarse edges from `start` to `end`.
        void CoarseQuads(int start, int end) {
            Span<int> ring = stackalloc int[4];
            Span<int> at = stackalloc int[3];
            Span<int> cell = stackalloc int[3];

            for (var listed = start; (listed < end); listed++) {
                var (axis, i, j, k) = CoarseEdge(cells: coarse, place: coarseEdges[listed]);
                var u = ((axis + 1) % 3);
                var v = ((axis + 2) % 3);

                at[axis] = (i * factor[axis]);
                at[u] = (j * factor[u]);
                at[v] = (k * factor[v]);

                var firstCorner = grid.Corner(x: at[0], y: at[1], z: at[2]);
                var first = false;
                at[axis] = ((i + 1) * factor[axis]);
                var secondCorner = grid.Corner(x: at[0], y: at[1], z: at[2]);

                var complete = true;

                for (var corner = 0; (corner < 4); corner++) {
                    cell[axis] = i;
                    cell[u] = (j - (((corner == 0) || (corner == 3)) ? 1 : 0));
                    cell[v] = (k - ((corner < 2) ? 1 : 0));

                    if (!coarseCells.TryGetValue(key: CoarseIndex(x: cell[0], y: cell[1], z: cell[2]), value: out var whole)) {
                        complete = false;
                        break;
                    }

                    if (corner == 0) { first = (whole.Topology & (1 << ((1 << u) | (1 << v)))) != 0; }
                    var patch = PatchOfEdge[whole.Topology][EdgeIndex(axis: axis, u: (j - cell[u]), v: (k - cell[v]))];

                    ring[corner] = ((patch < 0) ? -1 : (whole.Vertex + patch));
                    complete &= (ring[corner] >= 0);
                }

                if (complete) {
                    Emit(around: ring, axis: axis, firstCorner: firstCorner, firstInside: first, secondCorner: secondCorner);
                }
            }
        }

        grid.Phase(phase: "refined-coarse-quads");
        for (var start = 0; (start < coarseEdges.Length); start += ResumeItems) {
            CoarseQuads(end: Math.Min(val1: coarseEdges.Length, val2: (start + ResumeItems)), start: start);
            yield return false;
        }

        // Emits the quads of the crossing edges from `start` to `end` that a refined cell touches: every sign-changing edge
        // of a crossed fine cell, once, in ascending key order.
        void FineQuads(int start, int end) {
            var crossingKeys = grid.CrossingKeys;
            Span<int> ring = stackalloc int[4];
            Span<int> at = stackalloc int[3];
            Span<int> cell = stackalloc int[3];
            Span<int> home = stackalloc int[3];

            for (var listed = start; (listed < end); listed++) {
                var crossingKey = crossingKeys[listed];

                if ((crossingKey & 1L) != 0) { continue; }
                var axis = (int)((crossingKey >> 1) % 3);
                var u = (axis + 1) % 3;
                var v = (axis + 2) % 3;
                (at[0], at[1], at[2]) = grid.Coordinates(crossingKey / 6);

                if ((at[u] < 1) || (at[u] >= cells[u]) || (at[v] < 1) || (at[v] >= cells[v])) {
                    continue;
                }

                var firstCorner = crossingKey / 6;
                var first = false;
                at[axis]++;
                var secondCorner = grid.Corner(x: at[0], y: at[1], z: at[2]);
                at[axis]--;

                var complete = true;
                // On an unsplit axis a coarse crossing also has a unit edge key. Only a refined ring member gives
                // this pass ownership of that crossing. The coarse pass owns rings made entirely of whole cells.
                var touchesRefined = false;

                for (var corner = 0; (corner < 4); corner++) {
                    cell[axis] = at[axis];
                    cell[u] = (at[u] - (((corner == 0) || (corner == 3)) ? 1 : 0));
                    cell[v] = (at[v] - ((corner < 2) ? 1 : 0));
                    // The crossed fine list already proves refinement. Only a missing member needs
                    // the coarse coordinates and band lookup that distinguish a seam from an empty cell.
                    if (fineCells.TryGetValue(FineKey(cell[0], cell[1], cell[2]), out var fine)) {
                        var du = at[u] - cell[u];
                        var dv = at[v] - cell[v];
                        if (!touchesRefined) {
                            first = (fine.Topology & (1 << ((du << u) | (dv << v)))) != 0;
                            touchesRefined = true;
                        }
                        var patch = PatchOfEdge[fine.Topology][EdgeIndex(axis, du, dv)];
                        if (patch < 0) { complete = false; break; }
                        ring[corner] = fine.Vertex + patch;
                        continue;
                    }
                    home[0] = cell[0] / factor.X;
                    home[1] = cell[1] / factor.Y;
                    home[2] = cell[2] / factor.Z;
                    var vertex = -1;
                    if (!grid.Refined(home[0], home[1], home[2]) && coarseCells.TryGetValue(key: CoarseIndex(x: home[0], y: home[1], z: home[2]), value: out var whole)) {
                        var lu = (at[u] - (home[u] * factor[u]));
                        var lv = (at[v] - (home[v] * factor[v]));
                        var onU = ((lu == 0) || (lu == factor[u]));
                        var onV = ((lv == 0) || (lv == factor[v]));
                        var patch = -1;

                        if (onU && onV) {
                            patch = PatchOfEdge[whole.Topology][EdgeIndex(axis: axis, u: (lu / factor[u]), v: (lv / factor[v]))];
                        }
                        // A single patch owns every transition. Only a tie between patches needs the
                        // interpolated surface point and a search for the closest coarse crossing.
                        if (patch < 0 && EdgesOfPatch[whole.Topology].Length == 1) { patch = 0; }
                        if (patch < 0) {
                            var firstValue = grid.Value(x: at[0], y: at[1], z: at[2]);
                            at[axis]++;
                            var secondValue = grid.Value(x: at[0], y: at[1], z: at[2]);
                            at[axis]--;
                            var t = ((firstValue == secondValue) ? 0.5 : Math.Clamp(max: 1.0, min: 0.0, value: (firstValue / (firstValue - secondValue))));

                            patch = NearestPatch(
                                cx: home[0],
                                cy: home[1],
                                cz: home[2],
                                faceAxis: (onU ? u : (onV ? v : -1)),
                                faceSide: (onU ? (lu / factor[u]) : (onV ? (lv / factor[v]) : 0)),
                                topology: whole.Topology,
                                px: (at[0] + ((axis == 0) ? t : 0.0)),
                                py: (at[1] + ((axis == 1) ? t : 0.0)),
                                pz: (at[2] + ((axis == 2) ? t : 0.0))
                            );
                        }

                        vertex = ((patch < 0) ? -1 : (whole.Vertex + patch));
                    }

                    ring[corner] = vertex;
                    complete &= (vertex >= 0);
                }

                if (complete && touchesRefined) {
                    Emit(around: ring, axis: axis, firstCorner: firstCorner, firstInside: first, secondCorner: secondCorner);
                }
            }
        }

        var keyCount = grid.CrossingKeys.Length;

        grid.Phase(phase: "refined-fine-quads");
        for (var start = 0; (start < keyCount); start += ResumeItems) {
            FineQuads(end: Math.Min(val1: keyCount, val2: (start + ResumeItems)), start: start);
            yield return false;
        }

        // When every cell owns its patches outright, Merge's vertex and side maps are both identity.
        // Reuse the placed vertices, keep the usual crease handoffs and run the same outward settle.
        if (!merges) {
            grid.Phase("refined-direct");
            HandOff(grid, positions.GetSpan(), features.GetSpan(), solveds.GetSpan(), besides.GetSpan(), handoffs.GetSpan(), CellVertex);
            var sides = RentedScope.Allocate<int>(products, quads.Length);
            var corners = RentedScope.Allocate<long>(products, quadCorners.Length);
            var axes = RentedScope.Allocate<sbyte>(products, quadAxes.Length);
            for (var start = 0; start < corners.Length; start += ResumeItems) {
                var count = Math.Min(ResumeItems, corners.Length - start);
                quads.AsSpan(4 * start, 4 * count).CopyTo(sides.Span[(4 * start)..]);
                quadCorners.AsSpan(start, count).CopyTo(corners.Span[start..]);
                quadAxes.AsSpan(start, count).CopyTo(axes.Span[start..]);
                yield return false;
            }
            foreach (var _ in Finish(grid, products, positions, normals, anchors, patches, features, solveds, besides,
                sides, corners, axes, helpersIdle, extracted)) { yield return false; }
            yield break;
        }

        // A piece whose merged vertex the settle had to return holds what one vertex cannot: the merge runs again with
        // those pieces split at their creases (SplitAtCreases).
        var unsplit = new MergeOutcome();

        grid.Phase(phase: "refined-merge");
        foreach (var _ in Merge(products: products, anchors: anchors, besides: besides, block: Block, patches: patches, cellVertex: CellVertex, features: features, grid: grid, handoffs: handoffs, normals: normals, owners: owners, positions: positions, quadAxes: quadAxes, quadCorners: quadCorners, quads: quads, solveds: solveds, planeData: planeData, planeStarts: planeStarts, planeEnds: planeEnds, outcome: unsplit, unheld: null, helpersIdle: helpersIdle)) { yield return false; }

        using var held = unsplit.Returned;

        if (held is null) {
            extracted.Value = unsplit.Surface;
            yield break;
        }

        var split = new MergeOutcome();

        grid.Phase(phase: "refined-merge-split");

        foreach (var _ in Merge(products: products, anchors: anchors, besides: besides, block: Block, patches: patches, cellVertex: CellVertex, features: features, grid: grid, handoffs: handoffs, normals: normals, owners: owners, positions: positions, quadAxes: quadAxes, quadCorners: quadCorners, quads: quads, solveds: solveds, planeData: planeData, planeStarts: planeStarts, planeEnds: planeEnds, outcome: split, unheld: held, helpersIdle: helpersIdle)) { yield return false; }
        // The split merge's own returned pieces would only matter to a third merge, which none runs.
        split.Returned?.Dispose();

        var defects = new StrongBox<(int Open, int NonManifold)>();

        grid.Phase(phase: "refined-defects");

        foreach (var _ in SideDefects(allocator: grid.Allocator, defects: defects, observer: grid.Workspace, quads: split.Surface!.Quads)) { yield return false; }

        var (open, nonManifold) = defects.Value;

        if ((open == 0) && (nonManifold == 0)) {
            extracted.Value = split.Surface;
            yield break;
        }

        // Splitting the ring's merged pieces along creases changes which fine quads survive. Two boundary runs can now
        // map onto the same pair of piece vertices. Keep the settled unsplit contour if the
        // crease retry worsens either kind of incidence. The same-resolution topology is decided before either merge.
        foreach (var _ in SideDefects(allocator: grid.Allocator, defects: defects, observer: grid.Workspace, quads: unsplit.Surface!.Quads)) { yield return false; }

        var (oldOpen, oldNonManifold) = defects.Value;

        extracted.Value = (((open <= oldOpen) && (nonManifold <= oldNonManifold)) ? split.Surface : unsplit.Surface);
    }

    // What a merge leaves once its steps end (Merge): the merged surface, and the pieces whose merged vertex its settle
    // returned, flagged by their roots, or null where it returned none, which the caller disposes.
    private sealed class MergeOutcome {
        public SdfSurface? Surface { get; set; }
        public OwnedBuffer<bool>? Returned { get; set; }
    }

    // Counts a surface's open and non-manifold polygon sides into `defects`, a few thousand quads a step. Count only the
    // polygon sides. Triangulation chooses its diagonals after the merge.
    private static IEnumerable<bool> SideDefects(Memory<int> quads, IAllocator? allocator, IAllocationObserver? observer, StrongBox<(int Open, int NonManifold)> defects) {
        using var sides = new OwnedLongMap<byte>(allocator, observer, capacity: (quads.Length / 2));
        var (open, nonManifold) = (0, 0);

        void Count(int start, int end) {
            var span = quads.Span;

            for (var at = start; (at < end); at += 4) {
                for (var corner = 0; (corner < 4); corner++) {
                    var a = span[at + corner];
                    var b = span[at + ((corner + 1) & 3)];

                    if (a == b) { continue; }
                    var side = PackedIntPair.PackUnordered(a: a, b: b);

                    if (!sides.TryGetValue(key: side, value: out var incidence)) {
                        sides.Add(key: side, value: 1);
                        open++;
                    } else if (incidence == 1) {
                        sides.Set(key: side, value: 2);
                        open--;
                    } else if (incidence == 2) {
                        sides.Set(key: side, value: 3);
                        nonManifold++;
                    }
                }
            }
        }

        for (var start = 0; (start < quads.Length); start += (4 * ResumeItems)) {
            Count(end: Math.Min(val1: quads.Length, val2: (start + (4 * ResumeItems))), start: start);
            yield return false;
        }
        defects.Value = (open, nonManifold);
    }

    // A cell ExtractRefined's numbering pass met: its topology (TopologyAt), the block its vertices merge into (OwnerOf) or
    // -1, its low corner in fine lattice coordinates, its fine cells a side, and its first vertex; it holds one vertex a
    // patch of its topology.
    private readonly record struct VertexCell(ushort Topology, ushort DevicePatches, int Owner, int X, int Y, int Z, SdfLatticeAxes Stride, int First);
    // Placement appends directly to the group's ordered planes and handoffs. Each suspended cell cursor owns
    // its offsets, so other groups can run without a nested fork, a barrier or a second copy of the planes.
    private sealed class VertexPlacement<TLattice> where TLattice : ISdfContourLattice {
        private readonly TLattice m_grid;
        private readonly OwnedBuffer<VertexCell> m_cells;
        private readonly int m_vertices;
        private readonly OwnedBuffer<double> m_positions, m_normals, m_anchors, m_patches;
        private readonly OwnedBuffer<int> m_owners, m_planeStarts, m_planeEnds;
        private readonly OwnedBuffer<bool> m_features, m_solveds;
        private readonly OwnedBuffer<sbyte> m_besides;
        private readonly OwnedBuffer<double> m_planeData;
        private readonly OwnedBuffer<(int Vertex, double X, double Y, double Z)> m_handoffList;
        public VertexPlacement(TLattice grid, OwnedBuffer<VertexCell> cells, int vertices, OwnedBuffer<double> positions, OwnedBuffer<double> normals, OwnedBuffer<double> anchors, OwnedBuffer<double> patches, OwnedBuffer<int> owners, OwnedBuffer<int> planeStarts, OwnedBuffer<int> planeEnds, OwnedBuffer<bool> features, OwnedBuffer<bool> solveds, OwnedBuffer<sbyte> besides, OwnedBuffer<double> planeData, OwnedBuffer<(int Vertex, double X, double Y, double Z)> handoffs) {
            (m_grid, m_cells, m_vertices) = (grid, cells, vertices);
            (m_positions, m_normals, m_anchors, m_patches) = (positions, normals, anchors, patches);
            (m_owners, m_planeStarts, m_planeEnds, m_features, m_solveds, m_besides) = (owners, planeStarts, planeEnds, features, solveds, besides);
            (m_planeData, m_handoffList) = (planeData, handoffs);
        }

        public IEnumerable<bool> Prepare() {
            foreach (var _ in Prepare(m_positions, 3 * m_vertices)) { yield return false; }
            foreach (var _ in Prepare(m_normals, 3 * m_vertices)) { yield return false; }
            foreach (var _ in Prepare(m_anchors, 3 * m_vertices)) { yield return false; }
            foreach (var _ in Prepare(m_patches, 3 * m_vertices)) { yield return false; }
            foreach (var _ in Prepare(m_owners, m_vertices)) { yield return false; }
            foreach (var _ in Prepare(m_planeStarts, m_vertices)) { yield return false; }
            foreach (var _ in Prepare(m_planeEnds, m_vertices)) { yield return false; }
            foreach (var _ in Prepare(m_features, m_vertices)) { yield return false; }
            foreach (var _ in Prepare(m_solveds, m_vertices)) { yield return false; }
            foreach (var _ in Prepare(m_besides, m_vertices)) { yield return false; }

            static IEnumerable<bool> Prepare<T>(OwnedBuffer<T> rows, int length) where T : unmanaged {
                rows.Resize(clear: false, length: length, preserve: false);
                var stride = Math.Max(1, 4096 / System.Runtime.CompilerServices.Unsafe.SizeOf<T>());
                for (var first = 0; first < length; first += stride * 64) {
                    for (var i = first; i < Math.Min(length, first + stride * 64); i += stride) { rows[i] = default; }
                    yield return false;
                }
            }
        }

        public IEnumerable<bool> Place() {
            var geometry = m_grid.Geometry;
            for (var start = 0; start < m_cells.Length;) {
                var first = m_cells[start].First;
                var stop = start;
                while (stop < m_cells.Length) {
                    var cell = m_cells[stop];
                    if (cell.First - first + EdgesOfPatch[cell.Topology].Length > SdfGeometryPackets.MaxContourRows) { break; }
                    stop++;
                }
                var rows = (stop == m_cells.Length ? m_vertices : m_cells[stop].First) - first;
                using var packet = rows >= 256 ? geometry?.Begin(SdfGeometryKind.Contour, rows) : null;
                var row = 0;
                for (var at = start; at < stop; at++) {
                    PlaceCell(at, ref row, packet, answering: false);
                    if ((at & 31) == 31) { yield return false; }
                }
                if (packet is not null && row > 0) {
                    packet.Submit(row);
                    yield return false;
                    row = 0;
                    for (var at = start; at < stop; at++) {
                        if (m_cells[at].DevicePatches != 0) { PlaceCell(at, ref row, packet, answering: true); }
                        if ((at & 31) == 31) { yield return false; }
                    }
                }
                start = stop;
            }
        }

        // DevicePatches uses the padding after the topology. Each set bit names one dense packet row
        // in placement order, so CPU-only patches consume neither a device lane nor a second placement.
        private void PlaceCell(int at, ref int row, SdfGeometryPackets.Packet? packet, bool answering) {
            ushort packed = 0;
            var grid = m_grid;
            var planes = m_planeData;
            var handoffs = m_handoffList;
            var (topology, devicePatches, owner, x, y, z, stride, first) = m_cells[at];
            var mask = (topology & 0xFF);
            var patches = EdgesOfPatch[topology];

            for (var patch = 0; patch < patches.Length; patch++) {
                if (answering && (devicePatches & (1 << patch)) == 0) { continue; }
                var vertex = first + patch;
                var input = packet is null ? Span<float>.Empty : MemoryMarshal.Cast<uint, float>(packet.Input.Span.Slice(32 * row, 32));
                if (answering) {
                    var answer = packet!.Output.Span.Slice(4 * row, 4);
                    row++;
                    if (answer[3] == 0x80000001u) {
                        var point = MemoryMarshal.Cast<uint, float>(answer);
                        var (u, v, w) = ((double)point[0], (double)point[1], (double)point[2]);
                        if (!(u > 0 && u < 1 && v > 0 && v < 1 && w > 0 && w < 1)) {
                            throw new InvalidOperationException("Invalid dual vertex returned by the geometry kernel.");
                        }
                        (m_positions[3 * vertex], m_positions[3 * vertex + 1], m_positions[3 * vertex + 2]) =
                            grid.World(x + u * stride.X, y + v * stride.Y, z + w * stride.Z);
                        var (dx, dy, dz) = (u - input[0], v - input[1], w - input[2]);
                        m_solveds[vertex] = dx * dx + dy * dy + dz * dz > SolvedDrift * SolvedDrift;
                        continue;
                    }
                    if (answer[3] != 0x80000000u) { throw new InvalidOperationException("Missing contour kernel result."); }
                    input = default;
                } else {
                    input.Clear();
                }
                var (edges, facing) = patches[patch];

                // A fine vertex its cell merges keeps its crossings' tangent planes for the merged vertex's placement.
                var records = ((owner >= 0) && grid.CrossingNormals);
                var planeStart = planes.Length;
                var (px, py, pz) = SdfDualContouring.Place(anchor: out var anchor, beside: out var beside, beyond: out var beyond, crossingNormal: out var crossingNormal, edges: edges, feature: out var feature, flat: out var flat, grid: grid, mask: mask, solved: out var solved, stride: stride, worldPlanes: (records && !answering ? planes : null), x: x, y: y, z: z, packed: input);
                var deferred = !input.IsEmpty && input[3] > 0f;
                if (deferred) {
                    packed |= (ushort)(1 << patch);
                    row++;
                }
                var (ax, ay, az) = grid.World(x: (x + (anchor.X * stride.X)), y: (y + (anchor.Y * stride.Y)), z: (z + (anchor.Z * stride.Z)));
                var (wx, wy, wz) = deferred ? (ax, ay, az) : grid.World(x: (x + (px * stride.X)), y: (y + (py * stride.Y)), z: (z + (pz * stride.Z)));
                var (tx, ty, tz) = facing;
                var (nx, ny, nz) = VertexNormal(crossingNormal: crossingNormal, crossings: (feature || flat), grid: grid, x: wx, y: wy, z: wz);

                (m_anchors[(3 * vertex)], m_anchors[((3 * vertex) + 1)], m_anchors[((3 * vertex) + 2)]) = (ax, ay, az);
                (m_patches[(3 * vertex)], m_patches[((3 * vertex) + 1)], m_patches[((3 * vertex) + 2)]) = (tx, ty, tz);
                (m_positions[(3 * vertex)], m_positions[((3 * vertex) + 1)], m_positions[((3 * vertex) + 2)]) = (wx, wy, wz);
                (m_normals[(3 * vertex)], m_normals[((3 * vertex) + 1)], m_normals[((3 * vertex) + 2)]) = (nx, ny, nz);
                // A vertex its cell merges hands no crease over: its piece does, as one vertex (Merge).
                if ((owner < 0) && (beyond is var (bx, by, bz))) {
                    handoffs.Add(item: (vertex, (x + (bx * stride.X)), (y + (by * stride.Y)), (z + (bz * stride.Z))));
                }
                if (!answering) {
                    m_planeStarts[vertex] = (records ? planeStart : -1);
                    m_planeEnds[vertex] = planes.Length;
                }
                m_owners[vertex] = owner;
                m_features[vertex] = feature;
                m_solveds[vertex] = solved;
                m_besides[vertex] = beside;
            }
            if (packed != 0) { m_cells[at] = m_cells[at] with { DevicePatches = packed }; }
        }
    }
    // The point of a merged piece its fine vertices' crossings (`planes`: world space nx, ny, nz, wx, wy, wz each) meet at:
    // on both fitted quadratic patches for a two-face crease (TryCurvedCrease), or where every tangent plane passes within
    // MergedResidual of a fine cell root mean square, solved toward the piece's mean along the planes' common null space,
    // with how far past the piece's block `block` (its low corner in fine lattice coordinates and its fine cells a side) it
    // lies, in blocks (zero within it); null where the crossings do not meet. Where the point is a convex crease up to
    // FeatureReach past the block, `Inside` is the point the piece's vertex takes instead, the crease handed to the
    // neighbour (`HandOff`). `local` is the caller's scratch for the block's unit-coordinate tangent planes (4 values per
    // crossing).
    private static (double X, double Y, double Z, double Past, (double X, double Y, double Z)? Inside, bool HandOff, sbyte Beside, bool IsFeature)? MergedFeature<TLattice>(TLattice grid, (double X, double Y, double Z) mean, (int X, int Y, int Z, SdfLatticeAxes Size) block, ReadOnlySpan<double> planes, Span<double> local) where TLattice : ISdfRefinedContourLattice {
        var factor = block.Size;
        var low = grid.World(x: block.X, y: block.Y, z: block.Z);
        var high = grid.World(x: (block.X + factor.X), y: (block.Y + factor.Y), z: (block.Z + factor.Z));
        var (ex, ey, ez) = ((high.X - low.X), (high.Y - low.Y), (high.Z - low.Z));
        double a00 = 0, a01 = 0, a02 = 0, a11 = 0, a12 = 0, a22 = 0, b0 = 0, b1 = 0, b2 = 0;
        var (mx, my, mz) = (((mean.X - low.X) / ex), ((mean.Y - low.Y) / ey), ((mean.Z - low.Z) / ez));
        var count = (planes.Length / PlaneStride);

        for (var index = 0; (index < count); index++) {
            var plane = (PlaneStride * index);
            var localAt = (4 * index);
            var (wnx, wny, wnz) = (planes[plane], planes[(plane + 1)], planes[(plane + 2)]);
            var (wx, wy, wz) = (planes[(plane + 3)], planes[(plane + 4)], planes[(plane + 5)]);
            // n · (low + e q) = d, with n scaled by e and the plane normalised.
            var (nx, ny, nz) = ((wnx * ex), (wny * ey), (wnz * ez));
            var length = Math.Sqrt(d: (((nx * nx) + (ny * ny)) + (nz * nz)));
            var d = (((((wnx * (wx - low.X)) + (wny * (wy - low.Y))) + (wnz * (wz - low.Z)))) / length);

            (nx, ny, nz) = ((nx / length), (ny / length), (nz / length));
            (local[localAt], local[(localAt + 1)], local[(localAt + 2)], local[(localAt + 3)]) = (nx, ny, nz, d);
            a00 += (nx * nx); a01 += (nx * ny); a02 += (nx * nz);
            a11 += (ny * ny); a12 += (ny * nz); a22 += (nz * nz);
            b0 += (nx * d); b1 += (ny * d); b2 += (nz * d);
        }

        var cell = new CellSolve(A00: a00, A01: a01, A02: a02, A11: a11, A12: a12, A22: a22, B0: b0, B1: b1, B2: b2, Mean: (mx, my, mz));
        var tolerance = (MergedResidual / factor.Max);
        var planarSolved = cell.Solve(bias: FeatureBias, x: out var x, y: out var y, z: out var z);
        var residual = 0.0;

        if (planarSolved) {
            for (var plane = 0; (plane < local.Length); plane += 4) {
                var distance = ((((local[plane] * x) + (local[(plane + 1)] * y)) + (local[(plane + 2)] * z)) - local[(plane + 3)]);

                residual += (distance * distance);
            }
        }

        var planarMeets = ((count >= 4) && planarSolved && (residual <= ((tolerance * tolerance) * count)));
        var (faceA, faceB) = Faces(planes: local);
        var creases = faceA >= 0;
        // Taken, and so zeroed, only where a crease turns (Place's extraBuffer).
        var extraBuffer = (creases ? stackalloc double[(PlaneStride * 96)] : Span<double>.Empty);
        var extraLength = (creases ? GatherNeighbourCrossings(buffer: extraBuffer, grid: grid, stride: factor, x: block.X, y: block.Y, z: block.Z) : 0);

        if (TryCurvedCrease(
            alreadyPlanar: planarMeets,
            concave: out var curvedConcave,
            convex: out var curvedConvex,
            crease: out var curved,
            crossings: planes,
            extent: (ex, ey, ez),
            extraCrossings: extraBuffer[..extraLength],
            low: low,
            mean: (mx, my, mz),
            past: out var curvedPast,
            patchA: out var patchA,
            patchB: out var patchB,
            rms: true,
            tolerance: tolerance
        )) {
            (double X, double Y, double Z)? curvedInside = null;
            var curvedHandOff = false;
            var curvedBeside = ((sbyte)0);

            if ((curvedPast > tolerance) && (curvedPast <= grid.FeatureReach) && (curvedConvex || curvedConcave) &&
                cell.Solve(bias: MeanBias, x: out var csx, y: out var csy, z: out var csz)) {
                var held = cell.Inside(high: (1.0, 1.0, 1.0), low: (0.0, 0.0, 0.0), planes: local, x: csx, y: csy, z: csz);
                var scale = (((ex + ey) + ez) / 3.0);
                var rHeld = ToIsotropic(extent: (ex, ey, ez), mean: (mx, my, mz), point: held, scale: scale);
                var onBoth = ((Math.Abs(value: patchA.Distance(r: rHeld)) <= NearPlane) && (Math.Abs(value: patchB.Distance(r: rHeld)) <= NearPlane));

                curvedBeside = (curvedConvex ? ((sbyte)-1) : ((sbyte)1));
                curvedHandOff = (curvedConvex && !onBoth);
                var (ix, iy, iz) = (!onBoth
                    ? OwnCurvedSide(crease: curved, extent: (ex, ey, ez), held: held, high: (1.0, 1.0, 1.0), low: (0.0, 0.0, 0.0), mean: (mx, my, mz), patchA: patchA, patchB: patchB, scale: scale)
                    : held);

                curvedInside = ((low.X + (ix * ex)), (low.Y + (iy * ey)), (low.Z + (iz * ez)));
            }

            var effectivePast = (((curvedPast > tolerance) && !curvedConvex && !curvedConcave) ? double.PositiveInfinity : curvedPast);

            return ((low.X + (curved.X * ex)), (low.Y + (curved.Y * ey)), (low.Z + (curved.Z * ez)), effectivePast, curvedInside, curvedHandOff, curvedBeside, true);
        }

        if (!planarMeets) {
            return null;
        }

        var past = Math.Max(val1: 0.0, val2: (Math.Max(val1: Math.Abs(value: (x - 0.5)), val2: Math.Max(val1: Math.Abs(value: (y - 0.5)), val2: Math.Abs(value: (z - 0.5)))) - 0.5));
        (double X, double Y, double Z)? inside = null;
        var handOff = false;
        var beside = ((sbyte)0);

        // A convex crease past the cell, curved or straight, is the neighbour's that holds it, as Place keeps a cell's: the
        // piece's vertex stays inside the cell beside it. The mean-biased point past the cell sits a few hundredths of a
        // cell off the crease the neighbour's vertex lies on, a sliver strip between two rows of crease vertices.
        if ((past > 0.0) && (past <= grid.FeatureReach) && (faceA >= 0) && ConvexCrease(faceA: faceA, faceB: faceB, planes: local, point: (mx, my, mz)) &&
            cell.Solve(bias: MeanBias, x: out var sx, y: out var sy, z: out var sz)) {
            var (ix, iy, iz) = cell.Inside(high: (1.0, 1.0, 1.0), low: (0.0, 0.0, 0.0), planes: local, x: sx, y: sy, z: sz);

            beside = -1;
            handOff = !OnBoth(faceA: faceA, faceB: faceB, planes: local, point: (ix, iy, iz));
            if (handOff) {
                (ix, iy, iz) = OwnSide(crease: (x, y, z), faceA: faceA, faceB: faceB, held: (ix, iy, iz), mean: (mx, my, mz), planes: local);
            }
            inside = ((low.X + (ix * ex)), (low.Y + (iy * ey)), (low.Z + (iz * ez)));
        }

        return ((low.X + (x * ex)), (low.Y + (y * ey)), (low.Z + (z * ez)), past, inside, handOff, beside, (faceA >= 0));
    }
    // Merges the fine vertices of each connected piece of a block's surface into one (an unmeasured refined cell, or a
    // stride cell of a measured cell of a stride past one; `block` names each), at the feature point their crossings'
    // planes meet at (MergedFeature), inside the block where a convex crease lies past it, or at their mean, with their
    // mean normal, and drops the quads that collapse to fewer than three vertices. Two fine vertices of one block are one
    // piece when a quad joins them.
    // A vertex's planes are planeData[planeStarts[v]..planeEnds[v]], or none where planeStarts[v] is negative. The pieces
    // `unheld` flags by their roots (fine vertex indices) split at their creases first (SplitAtCreases), which gives
    // their fine vertices new owners in `owners`; the outcome's Returned flags, the same way, every piece whose merged
    // vertex the settle returned, or is null where it returned none. Both are native flags a fine vertex each, and the
    // caller disposes Returned. The merge runs as steps, yielding every few thousand vertices or quads of each serial
    // pass and between the forks that place a few hundred pieces each, and leaves its surface in `outcome` once it ends.
    private static IEnumerable<bool> Merge<TLattice>(TLattice grid, RentedScope? products, OwnedBuffer<double> positions, OwnedBuffer<double> normals, OwnedBuffer<double> anchors, OwnedBuffer<double> patches, OwnedBuffer<bool> features, OwnedBuffer<bool> solveds, OwnedBuffer<int> owners, OwnedBuffer<int> quads, OwnedBuffer<long> quadCorners, OwnedBuffer<sbyte> quadAxes, OwnedBuffer<double> planeData, OwnedBuffer<int> planeStarts, OwnedBuffer<int> planeEnds, OwnedBuffer<sbyte> besides, OwnedBuffer<(int Vertex, double X, double Y, double Z)> handoffs, Func<double, double, double, int> cellVertex, Func<int, (int X, int Y, int Z, SdfLatticeAxes Size)> block, OwnedBuffer<bool>? unheld, MergeOutcome outcome, Func<bool>? helpersIdle) where TLattice : ISdfRefinedContourLattice {
        var vertexCount = owners.Length;
        using var faces = new CreaseFaces(allocator: grid.Allocator, owners: owners, workspace: grid.Workspace);

        foreach (var _ in SplitAtCreases(block: block, faces: faces, grid: grid, owners: owners, planeData: planeData, planeEnds: planeEnds, planeStarts: planeStarts, positions: positions, quads: quads, unheld: unheld)) { yield return false; }

        if (faces.Count > 0) {
            var whole = block;

            block = owner => whole(faces.BlockOf(owner: owner));
        }

        using var pieceSets = new DisjointSet(count: vertexCount, owner: grid.Workspace);

        foreach (var _ in Pieces(owners: owners, quads: quads, sets: pieceSets)) { yield return false; }

        // A merged block can join two disjoint segments on its face to one pair of sites. Preserve
        // both fine patches at such a pinch before fitting planes or moving the coarse vertex.
        using var roots = new OwnedBuffer<int>(grid.Allocator, grid.Workspace);
        foreach (var _ in SeparateSheets(pieceSets, roots, vertexCount, quads, grid.Allocator, grid.Workspace)) { yield return false; }
        int Root(int vertex) => roots.Length == 0 ? vertex : roots[vertex];

        // A merged vertex is an unowned vertex or the root of a piece, so the merged arrays are sized exactly once and
        // filled in place, rather than grown as lists and copied.
        var mergedCount = 0;

        for (var start = 0; (start < vertexCount); start += ResumeItems) {
            var end = Math.Min(val1: vertexCount, val2: (start + ResumeItems));

            for (var vertex = start; (vertex < end); vertex++) {
                if ((owners[vertex] < 0) || (Root(vertex: vertex) == vertex)) { mergedCount++; }
            }
            yield return false;
        }

        using var scope = new RentedScope(allocator: grid.Allocator, owner: grid.Workspace);
        var remap = scope.Buffer<int>(length: vertexCount);
        // Per merged vertex, by its index: a piece's sums over its fine vertices, its root and whether any of them lies
        // on a crease, and where its fine vertices' tangent planes lie in `piecePlanes`. A merged index is numbered as its
        // piece is first met in vertex order, so walking the indices visits the pieces in that order.
        var pieces = scope.Buffer<Piece>(length: mergedCount);
        var mergedPositions = scope.Buffer<double>(length: (3 * mergedCount));
        var mergedNormals = scope.Buffer<double>(length: (3 * mergedCount));
        var mergedFeatures = RentedScope.Allocate<bool>(products, mergedCount);
        var mergedSolved = RentedScope.Allocate<bool>(products, mergedCount);
        var mergedBesides = RentedScope.Allocate<sbyte>(products, mergedCount);
        // Per merged vertex, where Settle returns it: an unowned vertex's own crossings' mean, a piece's fine vertices'
        // mean of theirs.
        var mergedAnchors = scope.Buffer<double>(length: (3 * mergedCount));
        var mergedPatches = scope.Buffer<double>(length: (3 * mergedCount));
        var merged = 0;

        remap.GetSpan().Fill(value: -1);
        pieces.GetSpan().Clear();

        // Gathers the fine vertices from `start` to `end` into their pieces, numbering each piece's merged vertex as it is
        // first met.
        void Gather(int start, int end) {
            for (var vertex = start; (vertex < end); vertex++) {
                var root = ((owners[vertex] >= 0) ? Root(vertex: vertex) : vertex);

                if (remap[root] < 0) {
                    remap[root] = merged;
                    for (var axis = 0; (axis < 3); axis++) {
                        mergedPositions[((3 * merged) + axis)] = positions[((3 * root) + axis)];
                        mergedNormals[((3 * merged) + axis)] = normals[((3 * root) + axis)];
                        mergedAnchors[((3 * merged) + axis)] = anchors[((3 * root) + axis)];
                        mergedPatches[((3 * merged) + axis)] = patches[((3 * root) + axis)];
                    }
                    mergedFeatures.Span[merged] = ((owners[root] < 0) && features[root]);
                    mergedSolved.Span[merged] = ((owners[root] < 0) && solveds[root]);
                    mergedBesides.Span[merged] = ((owners[root] < 0) ? besides[root] : ((sbyte)0));
                    merged++;
                }
                remap[vertex] = remap[root];
                if (owners[vertex] < 0) { continue; }

                ref var piece = ref pieces[remap[root]];

                piece.Root = root;
                piece.Count++;
                (piece.X, piece.Y, piece.Z) = ((piece.X + positions[(3 * vertex)]), (piece.Y + positions[((3 * vertex) + 1)]), (piece.Z + positions[((3 * vertex) + 2)]));
                (piece.AnchorX, piece.AnchorY, piece.AnchorZ) = ((piece.AnchorX + anchors[(3 * vertex)]), (piece.AnchorY + anchors[((3 * vertex) + 1)]), (piece.AnchorZ + anchors[((3 * vertex) + 2)]));
                (piece.PatchX, piece.PatchY, piece.PatchZ) = ((piece.PatchX + patches[(3 * vertex)]), (piece.PatchY + patches[((3 * vertex) + 1)]), (piece.PatchZ + patches[((3 * vertex) + 2)]));
                (piece.NormalX, piece.NormalY, piece.NormalZ) = ((piece.NormalX + normals[(3 * vertex)]), (piece.NormalY + normals[((3 * vertex) + 1)]), (piece.NormalZ + normals[((3 * vertex) + 2)]));
                piece.Feature |= features[vertex];
                // The piece's fine crossings' tangent planes, for its feature point, gathered below in vertex order: a face
                // a crease split off its piece keeps only that face's.
                if (planeStarts[vertex] >= 0) {
                    piece.HasPlanes = true;
                    piece.PlaneEnd += faces.Keep(destination: [], owner: owners[vertex], planes: planeData.GetSpan()[planeStarts[vertex]..planeEnds[vertex]]);
                }
            }
        }

        for (var start = 0; (start < vertexCount); start += ResumeItems) {
            Gather(end: Math.Min(val1: vertexCount, val2: (start + ResumeItems)), start: start);
            yield return false;
        }

        // Each piece's planes back to back, in its fine vertices' order: PlaneStart is where its run begins, and PlaneEnd
        // its end once the gather has filled it.
        var planeTotal = 0;

        void Lay(int start, int end) {
            for (var index = start; (index < end); index++) {
                ref var piece = ref pieces[index];
                var count = piece.PlaneEnd;

                piece.PlaneStart = piece.PlaneEnd = planeTotal;
                planeTotal += count;
            }
        }

        for (var start = 0; (start < merged); start += ResumeItems) {
            Lay(end: Math.Min(val1: merged, val2: (start + ResumeItems)), start: start);
            yield return false;
        }

        var piecePlanes = scope.Buffer<double>(length: planeTotal);

        void GatherPlanes(int start, int end) {
            for (var vertex = start; (vertex < end); vertex++) {
                if ((owners[vertex] < 0) || (planeStarts[vertex] < 0)) { continue; }

                ref var piece = ref pieces[remap[vertex]];

                piece.PlaneEnd += faces.Keep(destination: piecePlanes.GetSpan()[piece.PlaneEnd..], owner: owners[vertex], planes: planeData.GetSpan()[planeStarts[vertex]..planeEnds[vertex]]);
            }
        }

        for (var start = 0; (start < vertexCount); start += ResumeItems) {
            GatherPlanes(end: Math.Min(val1: vertexCount, val2: (start + ResumeItems)), start: start);
            yield return false;
        }

        // A scratch for a piece's planes in its block's unit coordinates (MergedFeature), 4 values per crossing, sized for
        // the longest piece.
        var longestRun = 0;

        for (var start = 0; (start < merged); start += ResumeItems) {
            var end = Math.Min(val1: merged, val2: (start + ResumeItems));

            for (var index = start; (index < end); index++) { longestRun = Math.Max(val1: longestRun, val2: (pieces[index].PlaneEnd - pieces[index].PlaneStart)); }
            yield return false;
        }

        var localLength = (4 * (longestRun / PlaneStride));
        using var mergedHandoffs = new OwnedBuffer<(int Vertex, double X, double Y, double Z)>(allocator: grid.Allocator, capacity: handoffs.Length, observer: grid.Workspace);
        var origin = grid.World(x: 0.0, y: 0.0, z: 0.0);
        var (unitX, unitY, unitZ) = grid.World(x: 1.0, y: 1.0, z: 1.0);
        var unit = (X: (unitX - origin.X), Y: (unitY - origin.Y), Z: (unitZ - origin.Z));

        for (var at = 0; (at < handoffs.Length); at++) {
            var (vertex, x, y, z) = handoffs[at];

            mergedHandoffs.Add(item: (remap[vertex], x, y, z));
        }

        // Invariant: the merged lists are those placing every piece one after another in merged order makes, whichever
        // thread places which run and wherever the chunks are cut. A piece's place reads only the lattice, the pieces and
        // the fine lists, none of which a partition writes, and writes only its own merged slots; the creases pieces hand
        // off are kept per partition and joined after each chunk in partition order, which is merged order since each
        // partition holds a contiguous run of a chunk and the chunks follow one another. Each partition's lists stay its
        // own from chunk to chunk: emptied once joined, and its scratch overwritten before a piece reads it.
        var pieceHandoffs = new OwnedBuffer<(int Vertex, double X, double Y, double Z)>?[PieceChunk.CeilingDivide(divisor: LeastPieceRun)];
        var pieceScratch = new OwnedBuffer<double>?[pieceHandoffs.Length];

        try {
            var placing = new SdfChunkedFork(body: (partition, start, end) => {
                var kept = (pieceHandoffs[partition] ??= new OwnedBuffer<(int Vertex, double X, double Y, double Z)>(allocator: grid.Allocator, observer: grid.Workspace));
                var localPlanes = (pieceScratch[partition] ??= OwnedBuffer<double>.OfLength(allocator: grid.Allocator, clear: false, length: localLength, observer: grid.Workspace));

                for (var index = start; (index < end); index++) {
                    MergePiece(index: index, kept: kept, localPlanes: localPlanes.GetSpan());
                }
            });

            for (var start = 0; (start < merged); start += PieceChunk) {
                var partitions = placing.Run(end: Math.Min(val1: merged, val2: (start + PieceChunk)), helpersIdle: helpersIdle, least: LeastPieceRun, start: start);

                for (var partition = 0; (partition < partitions); partition++) {
                    var kept = pieceHandoffs[partition]!;

                    mergedHandoffs.AddRange(items: kept.GetSpan());
                    kept.Clear();
                }
                yield return false;
            }
        } finally {
            foreach (var kept in pieceHandoffs) { kept?.Dispose(); }
            foreach (var scratch in pieceScratch) { scratch?.Dispose(); }
        }

        // Places one merged piece's vertex, and keeps the crease it hands off.
        void MergePiece(int index, OwnedBuffer<(int Vertex, double X, double Y, double Z)> kept, Span<double> localPlanes) {
            var piece = pieces[index];

            if (piece.Count == 0) { return; }

            var root = piece.Root;
            var at = (3 * index);
            var (x, y, z) = ((piece.X / piece.Count), (piece.Y / piece.Count), (piece.Z / piece.Count));

            // A lattice whose fine vertices lie on its features (CrossingNormals) keeps a sharp edge or corner through a
            // merged piece: the vertex is the point its fine crossings' curved patches or tangent planes meet at, where one
            // lies in the block (or into an uncrossed interior cell for a concave crease), and the vertices' mean
            // otherwise. A crease past the block into a cell that holds a vertex is that neighbour's to hold (HandOff),
            // and the piece's vertex stays inside the block, as Place keeps a cell's.
            var planeCount = ((piece.PlaneEnd - piece.PlaneStart) / PlaneStride);
            var meeting = (((piece.Count > 1) && piece.HasPlanes && (planeCount > 0)) ? MergedFeature(grid: grid, mean: (x, y, z), block: block(owners[root]), planes: piecePlanes.GetSpan().Slice(start: piece.PlaneStart, length: (PlaneStride * planeCount)), local: localPlanes.Slice(start: 0, length: (4 * planeCount))) : null);
            var split = faces.Splits(owner: owners[root]);
            var tolerance = (MergedResidual / block(owners[root]).Size.Max);
            var feature = ((meeting is var (fx, fy, fz, past, _, _, _, _) && (past <= tolerance)) ? (fx, fy, fz) : ((double X, double Y, double Z)?)null);
            var isFeature = (piece.Feature || (meeting is { IsFeature: true }));

            if ((feature is null) && (meeting is (var bx, var by, var bz, var reachPast, var inside, var handOff, var besideCrease, var meetingFeature)) && (piece.Feature || meetingFeature) && !split) {
                var (tx, ty, tz) = (((bx - origin.X) / unit.X), ((by - origin.Y) / unit.Y), ((bz - origin.Z) / unit.Z));
                var hasTarget = (cellVertex(tx, ty, tz) >= 0);
                var (tfx, tfy, tfz) = (((int)Math.Floor(tx)), ((int)Math.Floor(ty)), ((int)Math.Floor(tz)));
                var targetInside = ((tfx >= 0) && (tfy >= 0) && (tfz >= 0) && (tfx <= grid.CellsX) && (tfy <= grid.CellsY) && (tfz <= grid.CellsZ) && grid.Inside(corner: grid.Corner(x: tfx, y: tfy, z: tfz)));

                if ((inside is { } heldInside) && (besideCrease < 0)) {
                    if (handOff) {
                        kept.Add(item: (index, tx, ty, tz));
                    }
                    feature = heldInside;
                    mergedBesides.Span[index] = besideCrease;
                } else if (!hasTarget && targetInside && (besideCrease >= 0) && (reachPast <= CrossedClear)) {
                    feature = (bx, by, bz);
                } else if ((inside is { } concaveInside) && (besideCrease > 0)) {
                    (x, y, z) = concaveInside;
                    mergedBesides.Span[index] = besideCrease;
                }
            }
            (x, y, z) = (feature ?? (x, y, z));
            // A face split off a crease lies on that face alone, whatever crease its fine vertices touched.
            mergedFeatures.Span[index] = (!split && ((feature is not null) ? isFeature : ((piece.Count == 1) && features[root])));
            mergedSolved.Span[index] = true;

            mergedPositions[at] = x;
            mergedPositions[(at + 1)] = y;
            mergedPositions[(at + 2)] = z;
            mergedAnchors[at] = (piece.AnchorX / piece.Count);
            mergedAnchors[(at + 1)] = (piece.AnchorY / piece.Count);
            mergedAnchors[(at + 2)] = (piece.AnchorZ / piece.Count);
            (mergedPatches[at], mergedPatches[(at + 1)], mergedPatches[(at + 2)]) = (piece.PatchX, piece.PatchY, piece.PatchZ);

            // The merged vertex's normal is its fine vertices' mean normal.
            var (sx, sy, sz) = (piece.NormalX, piece.NormalY, piece.NormalZ);
            var length = Math.Sqrt(d: (((sx * sx) + (sy * sy)) + (sz * sz)));

            if (length > 1e-12) {
                mergedNormals[at] = (sx / length);
                mergedNormals[(at + 1)] = (sy / length);
                mergedNormals[(at + 2)] = (sz / length);
            }
        }

        HandOff(besides: mergedBesides.Span, features: mergedFeatures.Span, grid: grid, handoffs: mergedHandoffs.GetSpan(), positions: mergedPositions.GetSpan(), solveds: mergedSolved.Span, target: (x, y, z) => {
            var vertex = cellVertex(x, y, z);

            return ((vertex < 0) ? -1 : remap[vertex]);
        });

        // The vertices a quad keeps once its merged corners collapse, or zero for a quad that collapses to fewer than three.
        int Collapse(int quad, Span<int> distinct) =>
            MappedCorners(quads.AsSpan(4 * quad, 4), remap.GetSpan(), distinct);

        var keptQuads = 0;

        // Counts the quads from `start` to `end` that keep three vertices or more.
        void CountKept(int start, int end) {
            Span<int> distinct = stackalloc int[4];

            for (var quad = start; (quad < end); quad++) {
                if (Collapse(quad: quad, distinct: distinct) > 0) { keptQuads++; }
            }
        }

        for (var start = 0; (start < quadCorners.Length); start += ResumeItems) {
            CountKept(end: Math.Min(val1: quadCorners.Length, val2: (start + ResumeItems)), start: start);
            yield return false;
        }

        var mergedQuads = RentedScope.Allocate<int>(products, 4 * keptQuads);
        var mergedCorners = RentedScope.Allocate<long>(products, keptQuads);
        var mergedAxes = RentedScope.Allocate<sbyte>(products, keptQuads);

        keptQuads = 0;

        // Lists the merged quads of the quads from `start` to `end` that keep three vertices or more.
        void ListKept(int start, int end) {
            Span<int> distinct = stackalloc int[4];

            for (var quad = start; (quad < end); quad++) {
                var count = Collapse(quad: quad, distinct: distinct);

                if (count == 0) { continue; }
                mergedQuads.Span[(4 * keptQuads)] = distinct[0];
                mergedQuads.Span[((4 * keptQuads) + 1)] = distinct[1];
                mergedQuads.Span[((4 * keptQuads) + 2)] = distinct[2];
                mergedQuads.Span[((4 * keptQuads) + 3)] = distinct[((count == 4) ? 3 : 2)];
                mergedCorners.Span[keptQuads] = quadCorners[quad];
                mergedAxes.Span[keptQuads] = quadAxes[quad];
                keptQuads++;
            }
        }

        for (var start = 0; (start < quadCorners.Length); start += ResumeItems) {
            ListKept(end: Math.Min(val1: quadCorners.Length, val2: (start + ResumeItems)), start: start);
            yield return false;
        }

        using var settled = new OwnedBuffer<int>(allocator: grid.Allocator, observer: grid.Workspace);

        // A merged vertex can average several surface normals. Its patch's lattice directions still apply.
        foreach (var _ in Settle(allocator: grid.Allocator, anchors: mergedAnchors.Memory, axes: mergedAxes, besides: mergedBesides, features: mergedFeatures, helpersIdle: helpersIdle, normals: (grid.CrossingNormals ? mergedNormals : null), patches: mergedPatches, positions: mergedPositions, quads: mergedQuads, returned: settled, solveds: mergedSolved, workspace: grid.Workspace)) { yield return false; }

        var narrowedNormals = Narrowed(products: products, values: mergedNormals.GetSpan());

        yield return false;

        var narrowedPatches = Narrowed(products: products, values: mergedPatches.GetSpan());

        yield return false;

        var narrowedPositions = Narrowed(products: products, values: mergedPositions.GetSpan());
        // The returned pieces are flagged last, past every resume point, so the flags reach the outcome, whose caller
        // disposes them, in the step that makes them.
        OwnedBuffer<bool>? returned = null;

        for (var at = 0; (at < settled.Length); at++) {
            var vertex = settled[at];

            if (pieces[vertex].Count > 1) { (returned ??= OwnedBuffer<bool>.OfLength(allocator: grid.Allocator, clear: true, length: vertexCount, observer: grid.Workspace))[pieces[vertex].Root] = true; }
        }

        outcome.Returned = returned;
        outcome.Surface = new SdfSurface {
            Features = mergedFeatures,
            Beside = mergedBesides,
            Solved = mergedSolved,
            Normals = narrowedNormals,
            Patches = narrowedPatches,
            Positions = narrowedPositions,
            QuadAxes = mergedAxes,
            QuadCorners = mergedCorners,
            Quads = mergedQuads,
        };
    }
    // Joins, in `sets`, the fine vertices of each piece of the blocks' surfaces, a few thousand quads a step: two fine
    // vertices of one owner are one piece where a quad edge joins them. A set's root is its least vertex whatever order
    // the joins run in.
    private static IEnumerable<bool> Pieces(DisjointSet sets, OwnedBuffer<int> owners, OwnedBuffer<int> quads) {
        for (var start = 0; (start < quads.Length); start += (4 * ResumeItems)) {
            var end = Math.Min(val1: quads.Length, val2: (start + (4 * ResumeItems)));

            for (var quad = start; (quad < end); quad += 4) {
                for (var corner = 0; (corner < 4); corner++) {
                    var a = quads[(quad + corner)];
                    var b = quads[(quad + ((corner + 1) & 3))];

                    if ((owners[a] >= 0) && (owners[a] == owners[b])) {
                        sets.Union(first: a, second: b);
                    }
                }
            }
            yield return false;
        }
    }
    // Count only polygon sides the merge actually keeps. A collapsed strip with two distinct
    // corners contributes no sides, even if its fine edges ran between two different blocks.
    private static int MappedCorners(ReadOnlySpan<int> corners, ReadOnlySpan<int> map, Span<int> distinct) {
        var count = 0;
        foreach (var corner in corners) {
            var vertex = map[corner];
            if (count == 0 || distinct[count - 1] != vertex) { distinct[count++] = vertex; }
        }
        if (count > 1 && distinct[count - 1] == distinct[0]) { count--; }
        return count < 3 || (count == 4 && (distinct[0] == distinct[2] || distinct[1] == distinct[3])) ? 0 : count;
    }

    private static IEnumerable<bool> SeparateSheets(DisjointSet pieces, OwnedBuffer<int> roots, int count,
        OwnedBuffer<int> quads, IAllocator? allocator, IAllocationObserver? workspace) {
        const byte Merged = 1, Separate = 2;
        using var state = new OwnedBuffer<byte>(allocator, workspace);
        var joined = 0;
        for (var vertex = 0; vertex < count; vertex++) {
            if ((vertex & 2047) == 0) { yield return false; }
            var root = pieces.Find(vertex);
            if (vertex != root) {
                if (joined++ == 0) {
                    roots.Resize(count, clear: false, preserve: false);
                    state.Resize(count);
                    for (var before = 0; before < vertex; before++) {
                        if ((before & 2047) == 0) { yield return false; }
                        roots[before] = before;
                    }
                }
                state[root] = Merged;
            }
            if (joined != 0) { roots[vertex] = root; }
        }
        if (joined == 0) { yield break; }

        // Restoring one block may expose a side of a strip its neighbour is still collapsing.
        // Revisit the incidence only when a piece was removed. No rejected piece can rejoin.
        using var sides = new OwnedLongMap<byte>(allocator, workspace, Math.Min(quads.Length / 2, joined * 3));
        while (true) {
            var changed = false;
            for (var start = 0; start < quads.Length; start += 4 * ResumeItems) {
                Count(start, Math.Min(start + 4 * ResumeItems, quads.Length));
                yield return false;
            }
            if (!changed) { yield break; }
            sides.Clear();
            for (var vertex = 0; vertex < count; vertex++) {
                if ((vertex & 2047) == 0) { yield return false; }
                if (state[roots[vertex]] == Separate) { roots[vertex] = vertex; }
            }

            void Count(int first, int end) {
                Span<int> mapped = stackalloc int[4];
                for (var i = first; i < end; i += 4) {
                    var kept = MappedCorners(quads.AsSpan(i, 4), roots.GetSpan(), mapped);
                    for (var corner = 0; corner < kept; corner++) {
                        var a = mapped[corner];
                        var b = mapped[(corner + 1) % kept];
                        if (state[a] != Merged && state[b] != Merged) { continue; }
                        var side = PackedIntPair.PackUnordered(a, b);
                        if (!sides.TryGetValue(side, out var n)) { sides.Add(side, 1); }
                        else if (n == 1) { sides.Set(side, 2); }
                        else {
                            if (state[a] == Merged) { state[a] = Separate; }
                            if (state[b] == Merged) { state[b] = Separate; }
                            changed = true;
                        }
                    }
                }
            }
        }
    }

    // Splits each piece `unheld` names (by its root) whose fine crossings' planes meet along a crease past its block
    // into one piece per face, giving each face's fine vertices an owner of its own (CreaseFaces), and returns those
    // owners; none where `unheld` is null. Merge names the pieces whose merged vertex its settle returned. A block's
    // piece merges into one vertex, which lies on the crease where the crease lies in the block (MergedFeature); a piece
    // holding both faces of a crease the block does not hold has no point that lies on both, and its one vertex,
    // wherever it is put, lies on one face (or between them, inside the solid) while its quads reach the other: past the
    // fine vertices the neighbouring cells place between the block and the crease, it turns their shared triangles over,
    // so the settle returns it to its crossings' mean, inside the solid, and the field check then moves it onto the
    // nearer face, where the triangles toward the other face turn against the field. Where two solids touch along a line
    // (an XOR's pinch), the block beside the line sees both faces of one solid's wedge, whose edge is the line. A face's
    // piece keeps its vertex on that face; the quads that joined the two faces' fine vertices join the two faces'
    // vertices across the block, short of the crease the cells holding it place their vertices on. A fine vertex belongs
    // to the face most of its crossings' planes face nearer, or, crossing neither, to the face whose plane passes nearer.
    // It runs as steps, yielding every few thousand quads or vertices of each pass, and after each piece whose planes it
    // measures (MergedFeature).
    private static IEnumerable<bool> SplitAtCreases<TLattice>(CreaseFaces faces, TLattice grid, OwnedBuffer<int> owners, OwnedBuffer<int> quads, OwnedBuffer<double> positions, OwnedBuffer<double> planeData, OwnedBuffer<int> planeStarts, OwnedBuffer<int> planeEnds, Func<int, (int X, int Y, int Z, SdfLatticeAxes Size)> block, OwnedBuffer<bool>? unheld) where TLattice : ISdfRefinedContourLattice {
        var vertexCount = owners.Length;

        if ((unheld is null) || !grid.CrossingNormals) { yield break; }

        using var sets = new DisjointSet(count: vertexCount, owner: grid.Workspace);

        foreach (var _ in Pieces(owners: owners, quads: quads, sets: sets)) { yield return false; }

        // Each piece's fine vertices back to back, pieces by their roots' order, each in vertex order.
        using var scope = new RentedScope(allocator: grid.Allocator, owner: grid.Workspace);
        var starts = scope.Buffer<int>(length: (vertexCount + 1));
        var members = scope.Buffer<int>(length: vertexCount);

        starts.GetSpan().Clear();
        for (var start = 0; (start < vertexCount); start += ResumeItems) {
            var end = Math.Min(val1: vertexCount, val2: (start + ResumeItems));

            for (var vertex = start; (vertex < end); vertex++) {
                if (owners[vertex] >= 0) { starts[(sets.Find(element: vertex) + 1)]++; }
            }
            yield return false;
        }
        for (var start = 0; (start < vertexCount); start += ResumeItems) {
            var end = Math.Min(val1: vertexCount, val2: (start + ResumeItems));

            for (var root = start; (root < end); root++) { starts[(root + 1)] += starts[root]; }
            yield return false;
        }
        var fill = scope.Buffer<int>(length: vertexCount);

        starts.GetSpan().Slice(start: 0, length: vertexCount).CopyTo(destination: fill.GetSpan());
        yield return false;
        for (var start = 0; (start < vertexCount); start += ResumeItems) {
            var end = Math.Min(val1: vertexCount, val2: (start + ResumeItems));

            for (var vertex = start; (vertex < end); vertex++) {
                if (owners[vertex] >= 0) { members[fill[sets.Find(element: vertex)]++] = vertex; }
            }
            yield return false;
        }

        using var planes = new OwnedBuffer<double>(allocator: grid.Allocator, observer: grid.Workspace);
        using var local = new OwnedBuffer<double>(allocator: grid.Allocator, observer: grid.Workspace);

        for (var root = 0; (root < vertexCount); root++) {
            // A piece whose planes it measures costs a feature's solve, so a step stops after it; the rest are skipped a
            // few thousand a step.
            if (SplitPiece(root: root) || ((root % ResumeItems) == (ResumeItems - 1))) { yield return false; }
        }

        // Splits the piece whose root is `root` where it holds both faces of a crease past its block, and answers whether
        // it measured the piece's planes.
        bool SplitPiece(int root) {
            var piece = members.GetSpan().Slice(start: starts[root], length: (starts[(root + 1)] - starts[root]));

            if ((piece.Length < 2) || !unheld[root]) { return false; }

            var (mx, my, mz) = (0.0, 0.0, 0.0);

            planes.Clear();
            foreach (var vertex in piece) {
                (mx, my, mz) = ((mx + positions[(3 * vertex)]), (my + positions[((3 * vertex) + 1)]), (mz + positions[((3 * vertex) + 2)]));
                if (planeStarts[vertex] >= 0) { planes.AddRange(items: planeData.GetSpan()[planeStarts[vertex]..planeEnds[vertex]]); }
            }
            var planeCount = (planes.Length / PlaneStride);

            if (planeCount == 0) { return false; }
            local.Clear();
            for (var at = 0; (at < (4 * planeCount)); at++) { local.Add(item: 0.0); }

            var owner = owners[root];
            var meeting = MergedFeature(block: block(owner), grid: grid, local: local.GetSpan(), mean: ((mx / piece.Length), (my / piece.Length), (mz / piece.Length)), planes: planes.GetSpan());

            if (meeting is not { Past: > 0.0 } and not { IsFeature: true }) { return true; }

            var (faceA, faceB) = Faces(planes: local.GetSpan());

            if (faceA < 0) { return true; }

            var all = planes.GetSpan();
            var aAt = (PlaneStride * faceA);
            var bAt = (PlaneStride * faceB);
            var a = (X: all[aAt], Y: all[(aAt + 1)], Z: all[(aAt + 2)], D: (((all[aAt] * all[(aAt + 3)]) + (all[(aAt + 1)] * all[(aAt + 4)])) + (all[(aAt + 2)] * all[(aAt + 5)])));
            var b = (X: all[bAt], Y: all[(bAt + 1)], Z: all[(bAt + 2)], D: (((all[bAt] * all[(bAt + 3)]) + (all[(bAt + 1)] * all[(bAt + 4)])) + (all[(bAt + 2)] * all[(bAt + 5)])));
            var (onA, onB) = (0, 0);

            // Each fine vertex's face, held as its sign in `fill` (free once the members are listed): on A, or on B.
            foreach (var vertex in piece) {
                var votes = 0;

                for (var plane = Math.Max(val1: 0, val2: planeStarts[vertex]); (planeStarts[vertex] >= 0) && (plane < planeEnds[vertex]); plane += PlaneStride) {
                    var (nx, ny, nz) = (planeData[plane], planeData[(plane + 1)], planeData[(plane + 2)]);

                    votes += ((((nx * a.X) + (ny * a.Y)) + (nz * a.Z)) >= (((nx * b.X) + (ny * b.Y)) + (nz * b.Z))) ? 1 : -1;
                }
                if (votes == 0) {
                    var (px, py, pz) = (positions[(3 * vertex)], positions[((3 * vertex) + 1)], positions[((3 * vertex) + 2)]);

                    votes = (Math.Abs(value: ((((a.X * px) + (a.Y * py)) + (a.Z * pz)) - a.D)) <= Math.Abs(value: ((((b.X * px) + (b.Y * py)) + (b.Z * pz)) - b.D))) ? 1 : -1;
                }
                fill[vertex] = votes;
                (onA, onB) = ((votes > 0) ? ((onA + 1), onB) : (onA, (onB + 1)));
            }
            if ((onA == 0) || (onB == 0)) { return true; }

            var ownerA = faces.Add(block: owner, face: (a.X, a.Y, a.Z), other: (b.X, b.Y, b.Z));
            var ownerB = faces.Add(block: owner, face: (b.X, b.Y, b.Z), other: (a.X, a.Y, a.Z));

            foreach (var vertex in piece) { owners[vertex] = ((fill[vertex] > 0) ? ownerA : ownerB); }

            return true;
        }
    }
    // The owners SplitAtCreases gives the faces it splits off their pieces, numbered from the first number past every
    // block's owner: per face, the block it stands in, its normal and the other face's, by which its fine vertices'
    // crossings' planes are kept for its vertex (a plane facing nearer the other face is that face's). The faces are
    // native, charged to the lattice's workspace, and freed with the merge that holds them.
    private sealed class CreaseFaces : IDisposable {
        private readonly int m_first;
        private readonly OwnedBuffer<(int Block, (double X, double Y, double Z) Face, (double X, double Y, double Z) Other)> m_faces;

        // Numbers the faces from past every owner a block's fine vertices hold.
        public CreaseFaces(OwnedBuffer<int> owners, IAllocator? allocator, IAllocationObserver? workspace) {
            foreach (var owner in owners.GetSpan()) { m_first = Math.Max(val1: m_first, val2: (owner + 1)); }
            m_faces = new(allocator: allocator, observer: workspace);
        }

        public int Count => m_faces.Length;

        public int Add(int block, (double X, double Y, double Z) face, (double X, double Y, double Z) other) {
            m_faces.Add(item: (block, face, other));

            return (m_first + m_faces.Length - 1);
        }
        public void Dispose() => m_faces.Dispose();
        // The block an owner stands in: its own, or for a face split off a piece, that piece's.
        public int BlockOf(int owner) => (Splits(owner: owner) ? m_faces[(owner - m_first)].Block : owner);
        public bool Splits(int owner) => (owner >= m_first);
        // The crossings of `planes` (nx, ny, nz, wx, wy, wz each) a vertex of `owner` keeps, all of them or a split face's
        // own, copied to `destination` unless it is empty, and how many values they hold.
        public int Keep(int owner, ReadOnlySpan<double> planes, Span<double> destination) {
            var kept = 0;

            for (var plane = 0; (plane < planes.Length); plane += PlaneStride) {
                if (Splits(owner: owner) && !Keeps(owner: owner, plane: planes.Slice(start: plane, length: PlaneStride))) { continue; }
                if (!destination.IsEmpty) { planes.Slice(start: plane, length: PlaneStride).CopyTo(destination: destination[kept..]); }
                kept += PlaneStride;
            }

            return kept;
        }
        private bool Keeps(int owner, ReadOnlySpan<double> plane) {
            var (_, face, other) = m_faces[(owner - m_first)];

            return ((((plane[0] * face.X) + (plane[1] * face.Y)) + (plane[2] * face.Z)) >= (((plane[0] * other.X) + (plane[1] * other.Y)) + (plane[2] * other.Z)));
        }
    }
    // The values rounded to single precision, in an array of exactly their count.
    private static Memory<float> Narrowed(ReadOnlySpan<double> values, RentedScope? products) {
        var narrowed = RentedScope.Allocate<float>(products, values.Length);

        var into = narrowed.Span;
        for (var index = 0; index < values.Length; index++) { into[index] = (float)values[index]; }
        return narrowed;
    }
    // One merged vertex's piece, while Merge gathers it: its fine vertices' count and summed positions, crossings' means,
    // patch facings and normals, its root vertex, whether any fine vertex lies on a crease or records tangent planes, and
    // its planes' run in the gathered planes.
    private struct Piece {
        public int Count;
        public int Root;
        public double X, Y, Z;
        public double AnchorX, AnchorY, AnchorZ;
        public double PatchX, PatchY, PatchZ;
        public double NormalX, NormalY, NormalZ;
        public bool Feature;
        public bool HasPlanes;
        public int PlaneStart;
        public int PlaneEnd;
    }
    // Moves each convex crease a vertex's planes meet past its cell (Place's `beyond`, or a merged piece's past its
    // coarse cell) onto the vertex of the cell that holds it, `target`'s answer for the point in lattice coordinates:
    // that vertex takes the mean of the points handed to it, which lie on the crease, and becomes a crease vertex. A
    // cell's vertex holds one surface patch, which the crease bounds, so the vertex still lies on its patch there. Where
    // a crease the samples step across diagonally (an acute rim's, a tilted circle's) lies past the cell that sees both
    // its faces, the cell that holds it sees only one, and without the move no vertex lies on the crease there: the mesh
    // cuts its corner in a notch. A target that holds a crease of its own, a cell of several patches and a cell the
    // surface misses take none. A vertex that hands its crease over stays inside its cell and keeps its
    // crease mark, since its quads turn across the crease.
    private static void HandOff<TLattice>(TLattice grid, Span<double> positions, Span<bool> features, Span<bool> solveds, Span<sbyte> besides, ReadOnlySpan<(int Vertex, double X, double Y, double Z)> handoffs, Func<double, double, double, int> target) where TLattice : ISdfContourLattice {
        if (handoffs.Length == 0) {
            return;
        }

        // The vertices that hand a crease off, sorted for their membership test, and each point handed to a target with
        // its place in the hand-offs: sorted by target and then that place, each target's points sum in the order the
        // hand-offs list them. Both native, charged to the lattice's workspace.
        using var sources = new OwnedBuffer<int>(allocator: grid.Allocator, capacity: handoffs.Length, observer: grid.Workspace);
        using var moves = new OwnedBuffer<(int To, int Order, double X, double Y, double Z)>(allocator: grid.Allocator, capacity: handoffs.Length, observer: grid.Workspace);

        foreach (var handoff in handoffs) {
            sources.Add(item: handoff.Vertex);
        }
        sources.GetSpan().Sort();
        foreach (var (vertex, x, y, z) in handoffs) {
            var to = target(x, y, z);

            if ((to < 0) || (to == vertex) || (features[to] && (sources.GetSpan().BinarySearch(to) < 0))) {
                continue;
            }

            var (wx, wy, wz) = grid.World(x: x, y: y, z: z);

            moves.Add(item: (to, moves.Length, wx, wy, wz));
        }

        var moved = moves.GetSpan();

        moved.Sort();
        for (var at = 0; (at < moved.Length);) {
            var to = moved[at].To;
            var (sumX, sumY, sumZ, count) = (0.0, 0.0, 0.0, 0);

            for (; ((at < moved.Length) && (moved[at].To == to)); at++) {
                (sumX, sumY, sumZ, count) = ((sumX + moved[at].X), (sumY + moved[at].Y), (sumZ + moved[at].Z), (count + 1));
            }
            positions[(3 * to)] = (sumX / count);
            positions[((3 * to) + 1)] = (sumY / count);
            positions[((3 * to) + 2)] = (sumZ / count);
            features[to] = true;
            solveds[to] = true;
            besides[to] = 0;
        }
    }
    // Holds a contour to its lattice's orientation: a quad none of whose splits faces out (SdfContourFacing.Splits:
    // along the lattice edge it crosses, or along its corners' patches where it lies edge-on to that edge) has a vertex
    // placed past the region its quads allow or squashed into its neighbours' face, and the vertices its
    // planes, a hand-off or a merge moved return to their crossings' mean (`anchors`), which lies in the vertex's own
    // cell: the one of them whose return alone lets the quad face out, the farthest moved first, or all of them. The four
    // cells around a lattice edge lie in its four quadrants, so a quad whose vertices each lie in their own cell always
    // has a split that faces out; a merged piece's vertex stands for several cells and has no such region, so it is the
    // check alone that holds its triangles. A vertex returned is pinned by no crossing (`solveds`), so the bake's field
    // check moves it onto the surface, and is no crease; `returned`, when given, lists each vertex returned.
    //
    // Invariant: the vertices returned are those of walking every quad in order and testing each as the walk meets it.
    // Each round first tests every quad's facing against the round's starting positions, in runs on other threads while
    // helpersIdle allows; the walk takes a quad's tested facing unless one of its vertices was returned earlier in the
    // round (`returnedAt`), and tests that quad again. A test reads only its quad's four vertices' positions and their
    // patches, and only a return moves a vertex for good (the search for the one vertex puts back what it tries), so the
    // facing the walk takes is the one testing it then gives. The tests run a chunk of quads a fork, and the walk a few
    // thousand quads, a step each: no test reads what another writes, and the walk takes the quads in order whatever its
    // steps are, so the steps change nothing it returns.
    private static IEnumerable<bool> Settle(OwnedBuffer<double> positions, ReadOnlyMemory<double> anchors, OwnedBuffer<double>? normals, OwnedBuffer<double> patches, ReadOnlyMemory<int> quads, ReadOnlyMemory<sbyte> axes, Memory<bool> features, Memory<bool> solveds, Memory<sbyte> besides, IAllocator? allocator, IAllocationObserver? workspace, Func<bool>? helpersIdle, OwnedBuffer<int>? returned = null) {
        using var facing = new OwnedBuffer<bool>(allocator: allocator, observer: workspace);
        using var returnedAt = new OwnedBuffer<int>(allocator: allocator, observer: workspace);

        facing.Resize(clear: false, length: axes.Length, preserve: false);
        returnedAt.Resize(clear: true, length: (positions.Length / 3), preserve: false);

        static bool Moved(Span<double> positions, ReadOnlySpan<double> anchors, int vertex) =>
            ((positions[(3 * vertex)] != anchors[(3 * vertex)]) || (positions[((3 * vertex) + 1)] != anchors[((3 * vertex) + 1)]) || (positions[((3 * vertex) + 2)] != anchors[((3 * vertex) + 2)]));
        static void Return(Span<double> positions, ReadOnlySpan<double> anchors, Span<bool> features, Span<bool> solveds, Span<sbyte> besides, Span<int> returnedAt, int round, int vertex) {
            anchors.Slice(start: (3 * vertex), length: 3).CopyTo(destination: positions[(3 * vertex)..]);
            features[vertex] = false;
            besides[vertex] = 0;
            solveds[vertex] = true;
            returnedAt[vertex] = (round + 1);
        }

        var testing = new SdfChunkedFork(body: (_, start, end) => {
            var positionSpan = positions.GetSpan();
            var normalSpan = (normals is null) ? Span<double>.Empty : normals.GetSpan();
            var patchSpan = patches.GetSpan();
            var quadSpan = quads.Span;
            var axisSpan = axes.Span;
            var facingSpan = facing.GetSpan();

            for (var quad = start; (quad < end); quad++) {
                facingSpan[quad] = SdfContourFacing.HasSplit(axisSpan[quad], quadSpan.Slice(4 * quad, 4), positionSpan, patchSpan, normalSpan);
            }
        });

        // Walks round `round`'s quads from `start` to `end` in order, returning the moved vertices of each that faces out
        // along neither split, and answers whether any such quad held a moved vertex.
        bool Walk(int round, int start, int end) {
            Span<int> moved = stackalloc int[4];
            Span<double> held = stackalloc double[3];
            var anchorsNow = anchors.Span;
            var featuresNow = features.Span;
            var solvedsNow = solveds.Span;
            var besidesNow = besides.Span;
            var positionsNow = positions.GetSpan();
            var normalsNow = (normals is null) ? Span<double>.Empty : normals.GetSpan();
            var patchesNow = patches.GetSpan();
            var quadsNow = quads.Span;
            var axesNow = axes.Span;
            var facingNow = facing.GetSpan();
            var returnedNow = returnedAt.GetSpan();
            var moving = false;

            for (var quad = start; (quad < end); quad++) {
                var corners = quadsNow.Slice(start: (4 * quad), length: 4);
                var stale = ((returnedNow[corners[0]] > round) || (returnedNow[corners[1]] > round) || (returnedNow[corners[2]] > round) || (returnedNow[corners[3]] > round));

                if (stale ? SdfContourFacing.HasSplit(axesNow[quad], corners, positionsNow, patchesNow, normalsNow) : facingNow[quad]) { continue; }

                var count = 0;

                for (var corner = 0; (corner < ((corners[2] == corners[3]) ? 3 : 4)); corner++) {
                    if (Moved(positions: positionsNow, anchors: anchorsNow, vertex: corners[corner])) { moved[count++] = corners[corner]; }
                }
                if (count == 0) { continue; }
                moving = true;

                // The one vertex whose return lets the quad face out, the farthest from its crossings' mean first.
                var alone = -1;
                var farthest = -1.0;

                for (var index = 0; (index < count); index++) {
                    var vertex = moved[index];
                    var slot = positionsNow.Slice(start: (3 * vertex), length: 3);
                    var (dx, dy, dz) = ((slot[0] - anchorsNow[(3 * vertex)]), (slot[1] - anchorsNow[((3 * vertex) + 1)]), (slot[2] - anchorsNow[((3 * vertex) + 2)]));
                    var distance = (((dx * dx) + (dy * dy)) + (dz * dz));

                    if (distance <= farthest) { continue; }
                    slot.CopyTo(destination: held);
                    anchorsNow.Slice(start: (3 * vertex), length: 3).CopyTo(destination: slot);
                    if (SdfContourFacing.HasSplit(axesNow[quad], corners, positionsNow, patchesNow, normalsNow)) {
                        alone = vertex;
                        farthest = distance;
                    }
                    held.CopyTo(destination: slot);
                }
                if (alone >= 0) {
                    Return(anchors: anchorsNow, besides: besidesNow, features: featuresNow, positions: positionsNow, returnedAt: returnedNow, round: round, solveds: solvedsNow, vertex: alone);
                    returned?.Add(item: alone);
                    continue;
                }
                for (var index = 0; (index < count); index++) {
                    Return(anchors: anchorsNow, besides: besidesNow, features: featuresNow, positions: positionsNow, returnedAt: returnedNow, round: round, solveds: solvedsNow, vertex: moved[index]);
                    returned?.Add(item: moved[index]);
                }
            }

            return moving;
        }

        for (var round = 0; (round < SettleRounds); round++) {
            for (var start = 0; (start < axes.Length); start += FacingChunk) {
                _ = testing.Run(end: Math.Min(val1: axes.Length, val2: (start + FacingChunk)), helpersIdle: helpersIdle, least: LeastFacingRun, start: start);
                yield return false;
            }

            var any = false;

            for (var start = 0; (start < axes.Length); start += ResumeItems) {
                any |= Walk(end: Math.Min(val1: axes.Length, val2: (start + ResumeItems)), round: round, start: start);
                yield return false;
            }
            if (!any) { break; }
        }
    }
    // Refinement plans from the coarse lattice before it has rings. Use the topology that lattice would contour whole.
    internal static int PatchesAt<TLattice>(TLattice grid, int x, int y, int z) where TLattice : ISdfCornerSigns {
        var mask = MaskAt(grid: grid, x: x, y: y, z: z, stride: SdfLatticeAxes.One);
        if (DoubledFaces[mask] == 0) { return EdgesOfPatch[mask].Length; }

        var neighbours = Inward(x: x, y: y, z: z, cellsX: grid.CellsX, cellsY: grid.CellsY, cellsZ: grid.CellsZ);

        return EdgesOfPatch[TopologyAt(grid: grid, mask: mask, x: x, y: y, z: z, stride: SdfLatticeAxes.One, neighbours: neighbours)].Length;
    }

    private static (int X, int Y, int Z) Offset(int corner) =>
        (corner & 1, (corner >> 1) & 1, (corner >> 2) & 1);
    // Whether a cube edge lies on one face of the cube: the face whose corners all have bit `axis` equal to `side`.
    private static bool OnFace(int edge, int axis, int side) =>
        ((((CellEdges[edge].A >> axis) & 1) == side) && (((CellEdges[edge].B >> axis) & 1) == side));
    // The bit of a cube face in a topology's face bits: the face whose corners all have bit `axis` equal to `side`.
    private static int FaceBit(int axis, int side) => (1 << ((2 * axis) + side));
    // The faces of a corner-sign mask whose diagonal corners agree and whose neighbours differ, each its FaceBit.
    private static byte Ambiguous(int mask) {
        var faces = 0;

        for (var axis = 0; (axis < 3); axis++) {
            var (u, v) = (((axis + 1) % 3), ((axis + 2) % 3));

            for (var side = 0; (side < 2); side++) {
                var low = (side << axis);
                var (c00, c10, c01, c11) = (((mask >> low) & 1), ((mask >> (low | (1 << u))) & 1), ((mask >> (low | (1 << v))) & 1), ((mask >> (low | (1 << u) | (1 << v))) & 1));

                if ((c00 == c11) && (c10 == c01) && (c00 != c10)) { faces |= FaceBit(axis: axis, side: side); }
            }
        }

        return ((byte)faces);
    }
    // The faces of a corner-sign mask (FaceBit) whose four sign-changing edges one patch holds when every ambiguous face
    // separates its inside corners: the face's two segments belong to one patch.
    private static byte Doubled(int mask) {
        var faces = 0;
        var patchOfEdge = PatchOfEdge[mask];

        for (var axis = 0; (axis < 3); axis++) {
            for (var side = 0; (side < 2); side++) {
                if ((AmbiguousFaces[mask] & FaceBit(axis: axis, side: side)) == 0) { continue; }

                var patch = -1;
                var one = true;

                for (var edge = 0; (edge < CellEdges.Length); edge++) {
                    if ((patchOfEdge[edge] < 0) || !OnFace(axis: axis, edge: edge, side: side)) { continue; }
                    if (patch < 0) { patch = patchOfEdge[edge]; }
                    one &= (patchOfEdge[edge] == patch);
                }
                if (one) { faces |= FaceBit(axis: axis, side: side); }
            }
        }

        return ((byte)faces);
    }
    // The topology of the cell whose low corner is lattice corner (x, y, z), `stride` lattice cells a side, with
    // corner-sign mask `mask`: the mask, and above it the ambiguous faces whose inside corners the surface joins. An
    // ambiguous face separates its inside corners, except where the cell and the cell across it each hold the face's two
    // segments in one patch (Doubled): the two cells' vertices would then be joined by the quads of all four of the face's
    // edges, an edge four quads share. That is a gap between two faces thinner than the cell, whose outside corners the
    // lattice catches on a diagonal of the face; the face closes the gap instead, so each segment cuts off one outside
    // corner and the gap's two walls take vertices of their own. Only the faces in `neighbours` (FaceBit), whose cell
    // across is contoured at this cell's resolution, are asked. The decision reads both cells' corner signs the same way
    // from either side, so the two cells agree and the mesh has no crack.
    private static int TopologyAt<TLattice>(TLattice grid, int mask, int x, int y, int z, SdfLatticeAxes stride, int neighbours) where TLattice : ISdfCornerSigns {
        var doubled = (DoubledFaces[mask] & neighbours);

        if (doubled == 0) { return mask; }

        var faces = 0;
        Span<int> at = stackalloc int[3];

        for (var axis = 0; (axis < 3); axis++) {
            for (var side = 0; (side < 2); side++) {
                if ((doubled & FaceBit(axis: axis, side: side)) == 0) { continue; }

                (at[0], at[1], at[2]) = (x, y, z);
                at[axis] += ((side == 0) ? -stride[axis] : stride[axis]);
                var across = MaskAt(grid: grid, x: at[0], y: at[1], z: at[2], stride: stride);

                if ((DoubledFaces[across] & FaceBit(axis: axis, side: (1 - side))) != 0) { faces |= FaceBit(axis: axis, side: side); }
            }
        }

        return (mask | (faces << 8));
    }

    private static int MaskAt<TLattice>(TLattice grid, int x, int y, int z, SdfLatticeAxes stride) where TLattice : ISdfCornerSigns {
        var mask = 0;

        for (var corner = 0; (corner < 8); corner++) {
            var (dx, dy, dz) = Offset(corner: corner);

            if (grid.Inside(corner: grid.Corner(x: (x + (dx * stride.X)), y: (y + (dy * stride.Y)), z: (z + (dz * stride.Z))))) {
                mask |= (1 << corner);
            }
        }

        return mask;
    }
    // The faces (FaceBit) of cell (x, y, z) of a grid of cells that have a cell across them inside the grid.
    private static int Inward(int x, int y, int z, int cellsX, int cellsY, int cellsZ) =>
        (((x > 0) ? FaceBit(axis: 0, side: 0) : 0) | ((x < (cellsX - 1)) ? FaceBit(axis: 0, side: 1) : 0) |
        ((y > 0) ? FaceBit(axis: 1, side: 0) : 0) | ((y < (cellsY - 1)) ? FaceBit(axis: 1, side: 1) : 0) |
        ((z > 0) ? FaceBit(axis: 2, side: 0) : 0) | ((z < (cellsZ - 1)) ? FaceBit(axis: 2, side: 1) : 0));
    // The patches of a cell topology: the sign-changing cube edges joined by the marching-squares segments of the six
    // faces, each connected piece one patch. An ambiguous face cuts off each of its inside corners, or each of its outside
    // corners where `faces` holds its FaceBit.
    private static (sbyte[] PatchOfEdge, CellPatch[] EdgesOfPatch) Patches(int mask, int faces) {
        using var patchSets = new DisjointSet(count: CellEdges.Length);
        var changes = new bool[CellEdges.Length];

        for (var edge = 0; (edge < CellEdges.Length); edge++) {
            changes[edge] = ((((mask >> CellEdges[edge].A) ^ (mask >> CellEdges[edge].B)) & 1) != 0);
        }

        int Root(int edge) => patchSets.Find(element: edge);
        void Join(int first, int second) => patchSets.Union(first: first, second: second);

        var onFace = new int[4];

        for (var axis = 0; (axis < 3); axis++) {
            for (var side = 0; (side < 2); side++) {
                var count = 0;

                for (var edge = 0; (edge < CellEdges.Length); edge++) {
                    if (changes[edge] && OnFace(axis: axis, edge: edge, side: side)) {
                        onFace[count++] = edge;
                    }
                }

                if (count == 2) {
                    Join(first: onFace[0], second: onFace[1]);
                } else if (count == 4) {
                    // An ambiguous face: each corner it cuts off joins the two sign-changing edges that meet at it.
                    var cut = (((faces & FaceBit(axis: axis, side: side)) != 0) ? 0 : 1);

                    for (var corner = 0; (corner < 8); corner++) {
                        if (
                            (((corner >> axis) & 1) != side) ||
                            (((mask >> corner) & 1) != cut)
                        ) {
                            continue;
                        }

                        var first = -1;

                        for (var edge = 0; (edge < CellEdges.Length); edge++) {
                            if (
                                !changes[edge] ||
                                !OnFace(axis: axis, edge: edge, side: side) ||
                                ((CellEdges[edge].A != corner) && (CellEdges[edge].B != corner))
                            ) {
                                continue;
                            }

                            if (first < 0) {
                                first = edge;
                            } else {
                                Join(first: first, second: edge);
                            }
                        }
                    }
                }
            }
        }

        var patchOfEdge = new sbyte[CellEdges.Length];
        var numbers = new sbyte[CellEdges.Length];
        var patches = 0;

        Array.Fill(array: numbers, value: ((sbyte)-1));

        for (var edge = 0; (edge < CellEdges.Length); edge++) {
            if (!changes[edge]) {
                patchOfEdge[edge] = -1;

                continue;
            }

            var root = Root(edge: edge);

            if (numbers[root] < 0) {
                numbers[root] = ((sbyte)patches++);
            }

            patchOfEdge[edge] = numbers[root];
        }

        Span<ushort> edgesOfPatch = stackalloc ushort[patches];
        edgesOfPatch.Clear();
        for (var edge = 0; edge < patchOfEdge.Length; edge++) {
            var patch = patchOfEdge[edge];
            if (patch >= 0) { edgesOfPatch[patch] |= (ushort)(1 << edge); }
        }

        var cells = new CellPatch[patches];
        for (var i = 0; i < patches; i++) {
            cells[i] = new CellPatch(edgesOfPatch[i], SdfContourFacing.Patch(mask, CellEdges, edgesOfPatch[i]));
        }
        return (patchOfEdge, cells);
    }
    // The lattice's crossing on a sign-changing edge, as a fraction from its first corner. A sampled lattice refines
    // this root along the edge before measuring its normal; moving a linear estimate along its normal can find another
    // face of the solid instead. A cell `stride` lattice cells wide reads its corners `stride` samples apart.
    private static double Crossing<TLattice>(TLattice grid, int x, int y, int z, int a, int b, out int index, SdfLatticeAxes stride) where TLattice : ISdfContourLattice {
        var (ax, ay, az) = Offset(corner: a);

        var axis = BitOperations.TrailingZeroCount(value: (a ^ b));

        return grid.Crossing(index: out index, axis: axis, length: stride[axis], x: (x + (ax * stride.X)), y: (y + (ay * stride.Y)), z: (z + (az * stride.Z)));
    }
    // A vertex's unit normal: its crossings' mean normal where the lattice reads normals at its crossings
    // (ISdfContourLattice.CrossingNormals) and they do not cancel, the field's gradient at the vertex otherwise, and up
    // where neither has a direction.
    private static (double X, double Y, double Z) VertexNormal<TLattice>(TLattice grid, (double X, double Y, double Z) crossingNormal, bool crossings, double x, double y, double z) where TLattice : ISdfContourLattice {
        if (grid.CrossingNormals && crossings) {
            var length = Math.Sqrt(d: (((crossingNormal.X * crossingNormal.X) + (crossingNormal.Y * crossingNormal.Y)) + (crossingNormal.Z * crossingNormal.Z)));

            if (length > 1e-6) {
                return ((crossingNormal.X / length), (crossingNormal.Y / length), (crossingNormal.Z / length));
            }
        }

        return (grid.TryNormal(nx: out var nx, ny: out var ny, nz: out var nz, x: x, y: y, z: z) ? (nx, ny, nz) : (0.0, 1.0, 0.0));
    }
    // Whether every crossing faces within FlatCosine of the first: a cell crossed by one flat face alone.
    private static bool Flat(ReadOnlySpan<double> normals) {
        for (var plane = 3; (plane < normals.Length); plane += 3) {
            if ((((normals[0] * normals[plane]) + (normals[1] * normals[(plane + 1)])) + (normals[2] * normals[(plane + 2)])) < FlatCosine) {
                return false;
            }
        }

        return (normals.Length > 0);
    }    // The summed world normals of the crossings whose tangent planes pass within NearPlane of the vertex (cell
    // coordinates), the faces it lies on: a vertex on one face beside a crease takes that face's normal rather than a
    // blend with the crossings of the face across the crease, which its cell also holds. `all` sums every crossing's, for
    // a vertex no plane passes near.
    private static (double X, double Y, double Z) NearNormal((double X, double Y, double Z) all, ReadOnlySpan<double> normals, ReadOnlySpan<double> planes, (double X, double Y, double Z) point) {
        var (x, y, z) = (0.0, 0.0, 0.0);

        for (var plane = 0; ((4 * plane) < planes.Length); plane++) {
            var distance = ((((planes[(4 * plane)] * point.X) + (planes[((4 * plane) + 1)] * point.Y)) + (planes[((4 * plane) + 2)] * point.Z)) - planes[((4 * plane) + 3)]);

            if (Math.Abs(value: distance) <= NearPlane) {
                (x, y, z) = ((x + normals[(3 * plane)]), (y + normals[((3 * plane) + 1)]), (z + normals[((3 * plane) + 2)]));
            }
        }

        return ((((x * x) + (y * y)) + (z * z)) > 1e-12) ? (x, y, z) : all;
    }    // The vertex of the patch whose cube edges are `edges` (one bit an edge), in cell-local coordinates: the least-squares
    // point of the crossings' tangent planes, solved by Cramer's rule over the 3x3 normal equations with the mean-point
    // bias on the diagonal. A cell `stride` lattice cells wide (a coarse cell of a refined lattice) reads its corners
    // `stride` samples apart; the vertex is still in the cell's own unit coordinates. `crossingNormal` is the sum of the
    // crossings' unit world normals.
    // `worldPlanes`, when given, takes the crossings' unit normals and surface points in world space (nx, ny, nz, wx, wy,
    // wz each) for Merge. `anchor` is the crossings' mean, which lies in the cell.
    private static (double X, double Y, double Z) Place<TLattice>(TLattice grid, int mask, int edges, int x, int y, int z, out (double X, double Y, double Z) crossingNormal, out bool feature, out bool flat, out bool solved, out (double X, double Y, double Z)? beyond, out sbyte beside, out (double X, double Y, double Z) anchor, SdfLatticeAxes stride, OwnedBuffer<double>? worldPlanes = null, Span<float> packed = default) where TLattice : ISdfContourLattice {
        double sxMean = 0, syMean = 0, szMean = 0;
        var crossings = 0;
        beyond = null;
        beside = 0;
        Span<double> planes = stackalloc double[(4 * CellEdges.Length)];
        Span<double> crossingData = stackalloc double[(PlaneStride * CellEdges.Length)];
        // Each plane's unit normal in world space, which the vertex normal reads (NearNormal).
        Span<double> crossingNormals = stackalloc double[(3 * CellEdges.Length)];
        // Each plane's point on the surface, in the cell's unit coordinates (ClosingWalls).
        Span<double> crossingPoints = stackalloc double[(3 * CellEdges.Length)];
        var planeCount = 0;
        var lowWorld = grid.World(x: x, y: y, z: z);
        var highWorld = grid.World(x: (x + stride.X), y: (y + stride.Y), z: (z + stride.Z));
        var cellWorld = (X: (highWorld.X - lowWorld.X), Y: (highWorld.Y - lowWorld.Y), Z: (highWorld.Z - lowWorld.Z));

        crossingNormal = (0.0, 0.0, 0.0);
        feature = false;
        solved = false;

        for (var remaining = edges; remaining != 0; remaining &= remaining - 1) {
            var edge = BitOperations.TrailingZeroCount((uint)remaining);
            var (a, b) = CellEdges[edge];
            var t = Crossing(index: out var crossingIndex, a: a, b: b, grid: grid, stride: stride, x: x, y: y, z: z);

            var (ax, ay, az) = Offset(corner: a);
            var (bx, by, bz) = Offset(corner: b);
            var px = (ax + (t * (bx - ax)));
            var py = (ay + (t * (by - ay)));
            var pz = (az + (t * (bz - az)));

            var (wx, wy, wz) = grid.World(x: (x + (px * stride.X)), y: (y + (py * stride.Y)), z: (z + (pz * stride.Z)));

            sxMean += px;
            syMean += py;
            szMean += pz;
            crossings++;
            if (!grid.TryCrossingNormal(
                index: crossingIndex,
                nx: out var nx,
                ny: out var ny,
                nz: out var nz,
                wx: wx,
                wy: wy,
                wz: wz
            )) {
                continue;
            }

            var (onX, onY, onZ) = (wx, wy, wz);
            var (wnx, wny, wnz) = (nx, ny, nz);

            // The tangent planes are solved in cell coordinates: a world normal there is scaled by each axis's cell size.
            if (grid.CellExtent is var (ex, ey, ez)) {
                if (stride.X != stride.Y || stride.Y != stride.Z) {
                    (ex, ey, ez) = ((ex * stride.X), (ey * stride.Y), (ez * stride.Z));
                }
                (nx, ny, nz) = ((nx * ex), (ny * ey), (nz * ez));

                var length = Math.Sqrt(d: (((nx * nx) + (ny * ny)) + (nz * nz)));

                if (length <= 0.0) {
                    continue;
                }

                (nx, ny, nz) = ((nx / length), (ny / length), (nz / length));
            }

            var d = (((nx * px) + (ny * py)) + (nz * pz));

            crossingNormal = ((crossingNormal.X + wnx), (crossingNormal.Y + wny), (crossingNormal.Z + wnz));
            crossingNormals[(3 * planeCount)] = wnx;
            crossingNormals[((3 * planeCount) + 1)] = wny;
            crossingNormals[((3 * planeCount) + 2)] = wnz;

            var dataAt = (PlaneStride * planeCount);

            crossingData[dataAt] = wnx;
            crossingData[(dataAt + 1)] = wny;
            crossingData[(dataAt + 2)] = wnz;
            crossingData[(dataAt + 3)] = onX;
            crossingData[(dataAt + 4)] = onY;
            crossingData[(dataAt + 5)] = onZ;
            worldPlanes?.AddRange(items: [wnx, wny, wnz, onX, onY, onZ]);

            planes[(4 * planeCount)] = nx;
            planes[((4 * planeCount) + 1)] = ny;
            planes[((4 * planeCount) + 2)] = nz;
            planes[((4 * planeCount) + 3)] = d;
            crossingPoints[(3 * planeCount)] = px;
            crossingPoints[((3 * planeCount) + 1)] = py;
            crossingPoints[((3 * planeCount) + 2)] = pz;
            planeCount++;
        }

        var mean = (X: sxMean / crossings, Y: syMean / crossings, Z: szMean / crossings);
        anchor = mean;
        // A smooth cell with at most six good crossing planes can solve its dual on the device. A sharp cell,
        // a closing pair and a cell that needs a bounded solve retain the CPU placement below.
        if (!packed.IsEmpty && grid.FeatureReach > 0.0 && planeCount == crossings && planeCount is >= 3 and <= 6 &&
            Flat(crossingNormals[..(3 * planeCount)]) && Faces(planes[..(4 * planeCount)]).A < 0) {
            (packed[0], packed[1], packed[2], packed[3]) = ((float)mean.X, (float)mean.Y, (float)mean.Z, planeCount);
            (packed[4], packed[5], packed[6]) = ((float)cellWorld.X, (float)cellWorld.Y, (float)cellWorld.Z);
            for (var i = 0; i < 4 * planeCount; i += 4) {
                var (nx, ny, nz) = (planes[i], planes[i + 1], planes[i + 2]);
                (packed[8 + i], packed[9 + i], packed[10 + i]) = ((float)nx, (float)ny, (float)nz);
                packed[11 + i] = (float)(planes[i + 3] - (nx * mean.X + ny * mean.Y + nz * mean.Z));
            }
            flat = true;
            return mean;
        }
        // The CPU solve alone needs the normal equations. Preserve crossing order for its double sums.
        double a00 = 0, a01 = 0, a02 = 0, a11 = 0, a12 = 0, a22 = 0, b0 = 0, b1 = 0, b2 = 0;
        for (var i = 0; i < 4 * planeCount; i += 4) {
            var (nx, ny, nz, d) = (planes[i], planes[i + 1], planes[i + 2], planes[i + 3]);
            a00 += (nx * nx); a01 += (nx * ny); a02 += (nx * nz);
            a11 += (ny * ny); a12 += (ny * nz); a22 += (nz * nz);
            b0 += (nx * d); b1 += (ny * d); b2 += (nz * d);
        }
        var cell = new CellSolve(A00: a00, A01: a01, A02: a02, A11: a11, A12: a12, A22: a22, B0: b0, B1: b1, B2: b2, Mean: mean);
        var cellPlanes = planes[..(4 * planeCount)];
        var cellCrossings = crossingData[..(PlaneStride * planeCount)];
        var result = mean;
        var ownFace = -1;
        var closes = ClosingWalls(planes: cellPlanes, points: crossingPoints[..(3 * planeCount)], firstWall: out var firstWall, secondWall: out var secondWall, gap: out var gap);

        if (closes) {
            var bounds = Clear(edges: edges, mean: mean);
            var held = cell.Solve(bias: MeanBias, x: out var gx, y: out var gy, z: out var gz)
                ? cell.Inside(high: bounds.Item2, low: bounds.Item1, planes: cellPlanes, x: gx, y: gy, z: gz) : mean;

            var tip = ClosingPoint(firstWall, secondWall, held, bounds, out var meets);
            // The two faces of a thin solid can share a crease. Keep the faces separate
            // unless their actual line of intersection reaches this cell.
            closes = gap || meets;
            if (closes) {
                result = tip;
                beside = SdfContour.ClosingSeam;
            }
        }
        if (!closes && cell.Solve(bias: MeanBias, x: out var sx, y: out var sy, z: out var sz)) {
            var inside = ((sx >= 0.0) && (sx <= 1.0) && (sy >= 0.0) && (sy <= 1.0) && (sz >= 0.0) && (sz <= 1.0));
            var placed = false;
            var (lowClear, highClear) = Clear(edges: edges, mean: mean);

            // Where every plane passes through one point of the cell, the vertex is that point, solved again with a bias
            // only the planes' common null space (an edge's direction) feels: the mean-point bias draws it off its planes
            // toward the crossings' mean by a few hundredths of a cell, which along a crease between two faces leaves the
            // vertices stepping off the crease from cell to cell. Only a lattice whose crossings lie on the surface
            // (FeatureReach) can tell a point every plane passes through from planes that merely meet. A point that two of
            // its planes reach turned by more than the crease angle is a crease or corner of the surface (`feature`). The
            // point is taken inside the cell, or within FeatureResidual of it, as near as the planes are known to meet. A
            // convex crease up to FeatureReach past the cell, curved or straight, is the neighbour's that holds it
            // (`beyond`, HandOff), and this cell's vertex stays inside the cell (CellSolve.Inside, BesideCrease): one
            // taken past its cell lands beside the neighbour's and folds the quads they share into teeth, and one taken
            // at the mean-biased point past the cell sits a few hundredths of a cell off the crease the neighbour's lies
            // on, a sliver strip between two rows of crease vertices. A crease within TouchedCrease of the cell that the
            // point inside it already lies on stays this cell's: handed over, it would drag the neighbour's vertex along
            // the crease and leave the two a sliver apart. A curved face's crossings that turn more (a tube a cell or two
            // across) do not all pass through one point, and none of this applies.
            var planarMeets = ((planeCount >= 4) && (grid.FeatureReach > 0.0) && cell.Solve(bias: FeatureBias, x: out var pfx, y: out var pfy, z: out var pfz) && Meets(x: pfx, y: pfy, z: pfz, planes: cellPlanes));
            var (faceA, faceB) = grid.FeatureReach > 0.0 ? Faces(cellPlanes) : (-1, -1);
            var hasCreaseTurn = faceA >= 0;
            // Taken, and so zeroed, only for a cell with a crease to fit: zeroing its 4.6 KB costs more than placing a vertex
            // on a face.
            var extraBuffer = (hasCreaseTurn ? stackalloc double[(PlaneStride * 96)] : Span<double>.Empty);
            var extraLength = (hasCreaseTurn ? GatherNeighbourCrossings(buffer: extraBuffer, grid: grid, stride: stride, x: x, y: y, z: z) : 0);

            if (hasCreaseTurn && TryCurvedCrease(
                alreadyPlanar: planarMeets,
                concave: out var curvedConcave,
                convex: out var curvedConvex,
                crease: out var curved,
                crossings: cellCrossings,
                extent: cellWorld,
                extraCrossings: extraBuffer[..extraLength],
                low: lowWorld,
                mean: mean,
                past: out var curvedPast,
                patchA: out var patchA,
                patchB: out var patchB,
                rms: false,
                tolerance: CurvedResidual
            )) {
                if ((curvedPast <= 0.0) || (curvedPast <= FeatureResidual)) {
                    result = curved;
                    feature = true;
                    placed = true;
                } else if (curvedConvex && (curvedPast <= grid.FeatureReach)) {
                    var scale = (((cellWorld.X + cellWorld.Y) + cellWorld.Z) / 3.0);

                    beside = -1;
                    result = BesideCurvedCrease(crease: curved, extent: cellWorld, held: cell.Inside(high: highClear, low: lowClear, planes: cellPlanes, x: sx, y: sy, z: sz), high: highClear, low: lowClear, mean: mean, ownFace: out ownFace, patchA: patchA, patchB: patchB, scale: scale);
                    if ((ownFace < 0) || (curvedPast > TouchedCrease)) {
                        beyond = curved;
                    }
                    feature = true;
                    placed = true;
                } else if (curvedConcave && (curvedPast <= CrossedClear) && WithinInside(edges: edges, mask: mask, x: curved.X, y: curved.Y, z: curved.Z)) {
                    result = curved;
                    feature = true;
                    placed = true;
                } else if (curvedConcave && (curvedPast <= grid.FeatureReach)) {
                    var scale = (((cellWorld.X + cellWorld.Y) + cellWorld.Z) / 3.0);

                    beside = 1;
                    result = BesideCurvedCrease(crease: curved, extent: cellWorld, held: cell.Inside(high: highClear, low: lowClear, planes: cellPlanes, x: sx, y: sy, z: sz), high: highClear, low: lowClear, mean: mean, ownFace: out ownFace, patchA: patchA, patchB: patchB, scale: scale);
                    placed = true;
                }
            } else if ((grid.FeatureReach > 0.0) && cell.Solve(bias: FeatureBias, x: out var fx, y: out var fy, z: out var fz) &&
                Meets(x: fx, y: fy, z: fz, planes: cellPlanes)) {
                var past = (Math.Max(val1: Math.Abs(value: (fx - 0.5)), val2: Math.Max(val1: Math.Abs(value: (fy - 0.5)), val2: Math.Abs(value: (fz - 0.5)))) - 0.5);

                feature = (faceA >= 0);
                if ((past <= 0.0) || (feature && (past <= FeatureResidual))) {
                    result = (fx, fy, fz);
                    placed = true;
                } else if (feature && (past <= grid.FeatureReach) && ConvexCrease(faceA: faceA, faceB: faceB, planes: cellPlanes, point: mean)) {
                    beside = -1;
                    result = BesideCrease(crease: (fx, fy, fz), faceA: faceA, faceB: faceB, held: cell.Inside(high: (1.0, 1.0, 1.0), low: (0.0, 0.0, 0.0), planes: cellPlanes, x: sx, y: sy, z: sz), mean: mean, ownFace: out ownFace, planes: cellPlanes);
                    if ((ownFace < 0) || (past > TouchedCrease)) {
                        beyond = (fx, fy, fz);
                    }
                    placed = true;
                }
            }
            // A sharp feature whose faces' planes meet just past the cell (an edge the next cell holds but whose crossings
            // only this cell sees, a concave crease's) keeps the point they meet at, where clamping would cut the feature
            // off, while the point lies in the region the patch's quads allow and exits only across an all-inside face
            // (WithinInside). A point past a face the patch crosses or an outside face would turn its quads over or step
            // into empty air, so this cell's vertex clamps, as it does for a point the planes do not all pass through,
            // which is no feature, and for a convex crease the neighbour holds (`beyond`). A clamped vertex keeps clear of
            // the faces its patch crosses (Clear).
            if (!placed) {
                var reaches = (!inside && (beyond is null) && (Math.Max(val1: Math.Abs(value: (sx - 0.5)), val2: Math.Max(val1: Math.Abs(value: (sy - 0.5)), val2: Math.Abs(value: (sz - 0.5)))) <= (0.5 + grid.FeatureReach)) &&
                    Meets(x: sx, y: sy, z: sz, planes: cellPlanes) && WithinInside(edges: edges, mask: mask, x: sx, y: sy, z: sz));

                if (reaches) {
                    result = (sx, sy, sz);
                    beside = 0;
                } else {
                    result = cell.Inside(high: highClear, low: lowClear, planes: cellPlanes, x: sx, y: sy, z: sz);
                }
            }
        }

        // The crossings' mean lies on the surface where it is flat across the cell and within it where it curves; a vertex
        // the planes draw away from it (to their meeting point, or past the cell and back) may lie proud of a surface that
        // rounds within the cell.
        solved = (!closes && (((((result.X - mean.X) * (result.X - mean.X)) + ((result.Y - mean.Y) * (result.Y - mean.Y))) + ((result.Z - mean.Z) * (result.Z - mean.Z))) > (SolvedDrift * SolvedDrift)));
        if (ownFace >= 0) {
            var (ox, oy, oz) = (0.0, 0.0, 0.0);

            for (var plane = 0; (plane < planeCount); plane++) {
                if ((((crossingNormals[(3 * plane)] * crossingNormals[(3 * ownFace)]) + (crossingNormals[((3 * plane) + 1)] * crossingNormals[((3 * ownFace) + 1)])) + (crossingNormals[((3 * plane) + 2)] * crossingNormals[((3 * ownFace) + 2)])) >= CreaseCosine) {
                    (ox, oy, oz) = ((ox + crossingNormals[(3 * plane)]), (oy + crossingNormals[((3 * plane) + 1)]), (oz + crossingNormals[((3 * plane) + 2)]));
                }
            }
            crossingNormal = (ox, oy, oz);
        } else {
            crossingNormal = NearNormal(all: crossingNormal, normals: crossingNormals[..(3 * planeCount)], planes: planes[..(4 * planeCount)], point: result);
        }
        flat = ((ownFace >= 0) || Flat(normals: crossingNormals[..(3 * planeCount)]));

        return result;
    }
    // Whether a point in a cell's unit coordinates lies in the region the quads of the patch whose cube edges are `edges`
    // allow its vertex: behind every face of the cell that holds one of those edges running across it. A quad joins the
    // four cells around a sign-changing lattice edge, one in each quadrant about the edge's line, and faces out along the
    // edge while each vertex keeps to its own quadrant, so an edge bounds the vertex along the two axes it does not run
    // along, on its own side of the cell; a face the patch does not cross bounds nothing.
    private static bool Within(int edges, double x, double y, double z) {
        ReadOnlySpan<double> point = [x, y, z];

        for (var edge = 0; (edge < CellEdges.Length); edge++) {
            if ((edges & (1 << edge)) == 0) { continue; }

            var (a, b) = CellEdges[edge];
            var along = BitOperations.TrailingZeroCount(value: (a ^ b));

            for (var axis = 0; (axis < 3); axis++) {
                if ((axis != along) && ((((a >> axis) & 1) == 0) ? (point[axis] < 0.0) : (point[axis] > 1.0))) { return false; }
            }
        }

        return true;
    }
    // Whether `Within` allows `(x, y, z)` and every cell face it steps past lies wholly inside the solid (`mask`), so a
    // concave feature past the cell enters the solid rather than empty air.
    private static bool WithinInside(int mask, int edges, double x, double y, double z) {
        if (!Within(edges: edges, x: x, y: y, z: z)) {
            return false;
        }
        if ((x < 0.0) && ((mask & 0x55) != 0x55)) { return false; }
        if ((x > 1.0) && ((mask & 0xAA) != 0xAA)) { return false; }
        if ((y < 0.0) && ((mask & 0x33) != 0x33)) { return false; }
        if ((y > 1.0) && ((mask & 0xCC) != 0xCC)) { return false; }
        if ((z < 0.0) && ((mask & 0x0F) != 0x0F)) { return false; }
        if ((z > 1.0) && ((mask & 0xF0) != 0xF0)) { return false; }

        return true;
    }
    // The box of a cell's unit coordinates a vertex no feature pins keeps to (CellSolve.Inside): the cell, less
    // CrossedClear of it along each face that holds one of the patch's edges (`edges`) running across it, the faces
    // Within bounds it by. A vertex on such a face lies on the edge of its quadrant about that edge's line: the quad it
    // shares with the cell across the face has no width there, and which way its triangles turn is the two vertices'
    // rounding. A face the crossings' mean itself lies nearer than that keeps the mean's distance.
    private static ((double X, double Y, double Z) Low, (double X, double Y, double Z) High) Clear(int edges, (double X, double Y, double Z) mean) {
        Span<double> low = [0.0, 0.0, 0.0];
        Span<double> high = [1.0, 1.0, 1.0];
        ReadOnlySpan<double> held = [mean.X, mean.Y, mean.Z];

        for (var edge = 0; (edge < CellEdges.Length); edge++) {
            if ((edges & (1 << edge)) == 0) { continue; }

            var (a, b) = CellEdges[edge];
            var along = BitOperations.TrailingZeroCount(value: (a ^ b));

            for (var axis = 0; (axis < 3); axis++) {
                if (axis == along) { continue; }
                if (((a >> axis) & 1) == 0) {
                    low[axis] = Math.Min(val1: CrossedClear, val2: held[axis]);
                } else {
                    high[axis] = Math.Max(val1: (1.0 - CrossedClear), val2: held[axis]);
                }
            }
        }

        return ((low[0], low[1], low[2]), (high[0], high[1], high[2]));
    }
    // A pair of walls closer than one cell can close across air or meet at the tip of a
    // thin solid. Their most opposed normals turn within thirty degrees of opposite.
    // Every other crossing must face one of them. The two signed distances to the other
    // wall's plane distinguish an air gap from the interior of a blade.
    private static bool ClosingWalls(ReadOnlySpan<double> planes, ReadOnlySpan<double> points, out Vector4 firstWall, out Vector4 secondWall, out bool gap) {
        firstWall = secondWall = Vector4.Zero;
        gap = false;
        var count = (planes.Length / 4);
        var (first, second, opposed) = (-1, -1, -CreaseCosine);

        for (var a = 0; (a < count); a++) {
            for (var b = (a + 1); (b < count); b++) {
                var dot = (((planes[(4 * a)] * planes[(4 * b)]) + (planes[((4 * a) + 1)] * planes[((4 * b) + 1)])) + (planes[((4 * a) + 2)] * planes[((4 * b) + 2)]));

                if (dot < opposed) { (first, second, opposed) = (a, b, dot); }
            }
        }
        if (first < 0) { return false; }

        static double Front(ReadOnlySpan<double> planes, ReadOnlySpan<double> points, int plane, int point) =>
            ((((planes[(4 * plane)] * points[(3 * point)]) + (planes[((4 * plane) + 1)] * points[((3 * point) + 1)])) + (planes[((4 * plane) + 2)] * points[((3 * point) + 2)])) - planes[((4 * plane) + 3)]);

        var aToB = Front(plane: first, planes: planes, point: second, points: points);
        var bToA = Front(plane: second, planes: planes, point: first, points: points);
        gap = aToB + bToA > 0.0;
        if (!gap && (aToB >= 0.0 || bToA >= 0.0)) { return false; }

        // The gap's normal, from the second wall to the first: a crossing on a third face, where the gap meets a face
        // across it, turns more than sixty degrees from it.
        var (mx, my, mz) = ((planes[(4 * first)] - planes[(4 * second)]), (planes[((4 * first) + 1)] - planes[((4 * second) + 1)]), (planes[((4 * first) + 2)] - planes[((4 * second) + 2)]));
        var length = Math.Sqrt(d: (((mx * mx) + (my * my)) + (mz * mz)));

        for (var plane = 0; (plane < count); plane++) {
            var at = (4 * plane);
            var facing = (((planes[at] * mx) + (planes[(at + 1)] * my)) + (planes[(at + 2)] * mz));

            if (Math.Abs(value: facing) < (0.5 * length)) { return false; }
            var equation = new Vector4((float)planes[at], (float)planes[(at + 1)], (float)planes[(at + 2)], (float)planes[(at + 3)]);

            if (facing > 0.0) { firstWall += equation; } else { secondWall += equation; }
        }

        firstWall /= new Vector3(firstWall.X, firstWall.Y, firstWall.Z).Length();
        secondWall /= new Vector3(secondWall.X, secondWall.Y, secondWall.Z).Length();
        return true;
    }

    // Equal signed distances define the gap's midplane. On it the sum of the wall normals points toward wider air.
    // Take the nearest point on the intersection of the two walls when that line reaches the cell. Otherwise hold
    // the constrained solve's position along the gap and use the parallel line on its midplane through that position.
    private static (double X, double Y, double Z) ClosingPoint(Vector4 firstWall, Vector4 secondWall, (double X, double Y, double Z) held, ((double X, double Y, double Z) Low, (double X, double Y, double Z) High) bounds, out bool meets) {
        meets = false;
        var (across, along) = (firstWall - secondWall, firstWall + secondWall);
        var normal = new Vector3(across.X, across.Y, across.Z);
        var opening = new Vector3(along.X, along.Y, along.Z);
        var anchor = new Vector3((float)held.X, (float)held.Y, (float)held.Z);
        var middle = anchor + (normal * ((across.W - Vector3.Dot(normal, anchor)) / normal.LengthSquared()));
        var openingSquared = opening.LengthSquared();
        var low = new Vector3((float)bounds.Low.X, (float)bounds.Low.Y, (float)bounds.Low.Z);
        var high = new Vector3((float)bounds.High.X, (float)bounds.High.Y, (float)bounds.High.Z);

        if (openingSquared > 1e-8f) {
            var end = ((along.W - Vector3.Dot(opening, middle)) / openingSquared);
            var meeting = middle + (opening * end);
            var tangent = Vector3.Cross(normal, opening);
            var (first, last) = LineWithin(meeting, tangent, low, high);

            if (first <= last) {
                meets = true;
                middle = meeting + (tangent * Math.Clamp(0f, first, last));
            }
        }
        // Allow rounding at the cell boundary. Keep the constrained solve when the projected point falls outside.
        var bounded = Vector3.Clamp(middle, low, high);

        return (Vector3.DistanceSquared(middle, bounded) <= 1e-12f) ? (bounded.X, bounded.Y, bounded.Z) : held;
    }

    private static (float First, float Last) LineWithin(Vector3 point, Vector3 direction, Vector3 low, Vector3 high) {
        var (first, last) = (float.NegativeInfinity, float.PositiveInfinity);

        for (var axis = 0; (axis < 3); axis++) {
            var delta = direction[axis];

            if (MathF.Abs(delta) <= 1e-8f) {
                if ((point[axis] < low[axis]) || (point[axis] > high[axis])) { return (1f, 0f); }
                continue;
            }
            var (a, b) = ((low[axis] - point[axis]) / delta, (high[axis] - point[axis]) / delta);

            first = MathF.Max(first, MathF.Min(a, b));
            last = MathF.Min(last, MathF.Max(a, b));
        }

        return (first, last);
    }
    // A cell's tangent planes as their normal equations (the six distinct entries A and the right-hand side B, in the
    // cell's unit coordinates) and its crossings' mean, which a bias on the diagonal draws the solution toward.
    private readonly record struct CellSolve(double A00, double A01, double A02, double A11, double A12, double A22, double B0, double B1, double B2, (double X, double Y, double Z) Mean) {
        // The least-squares point of the planes with `bias` on the diagonal drawing it toward the crossings' mean, by
        // Cramer's rule; false where the system is singular.
        public bool Solve(double bias, out double x, out double y, out double z) {
            var (m00, m11, m22) = ((A00 + bias), (A11 + bias), (A22 + bias));
            var (r0, r1, r2) = ((B0 + (bias * Mean.X)), (B1 + (bias * Mean.Y)), (B2 + (bias * Mean.Z)));
            var det = (((m00 * ((m11 * m22) - (A12 * A12))) - (A01 * ((A01 * m22) - (A12 * A02)))) + (A02 * ((A01 * A12) - (m11 * A02))));

            x = ((((r0 * ((m11 * m22) - (A12 * A12))) - (A01 * ((r1 * m22) - (A12 * r2)))) + (A02 * ((r1 * A12) - (m11 * r2)))) / det);
            y = ((((m00 * ((r1 * m22) - (A12 * r2))) - (r0 * ((A01 * m22) - (A12 * A02)))) + (A02 * ((A01 * r2) - (r1 * A02)))) / det);
            z = ((((m00 * ((m11 * r2) - (r1 * A12))) - (A01 * ((A01 * r2) - (r1 * A02)))) + (r0 * ((A01 * A12) - (m11 * A02)))) / det);

            return (Math.Abs(value: det) >= 1e-12);
        }
        // The point within the box `low` to `high` of the cell (the cell itself, or the box Clear keeps a vertex to) for a
        // solution (x, y, z) past it: of the least-squares point with each coordinate past
        // the box held at the box's face (Bounded) and the point the segment from the crossings' mean toward the solution
        // leaves the box at (Clip), the one nearer the planes. Clamping each coordinate on its own leaves the free ones
        // where the unconstrained solve put them, off the planes, and along an edge the cells cannot resolve steps the
        // vertices into a staircase aligned with the lattice; the segment keeps them near the surface the crossings sample,
        // and the held solve keeps a corner the cell's faces cut on the corner.
        public (double X, double Y, double Z) Inside(double x, double y, double z, ReadOnlySpan<double> planes, (double X, double Y, double Z) low, (double X, double Y, double Z) high) {
            var held = Bounded(high: high, low: low, x: x, y: y, z: z);
            var clipped = Clip(from: Mean, high: high, low: low, to: (x, y, z));

            return ((Residual(point: clipped, planes: planes) < Residual(point: held, planes: planes)) ? clipped : held);
        }
        private (double X, double Y, double Z) Bounded(double x, double y, double z, (double X, double Y, double Z) low, (double X, double Y, double Z) high) {
            Span<double> point = [x, y, z];
            Span<bool> held = [false, false, false];
            ReadOnlySpan<double> least = [low.X, low.Y, low.Z];
            ReadOnlySpan<double> most = [high.X, high.Y, high.Z];

            for (var round = 0; (round < 3); round++) {
                var any = false;

                for (var axis = 0; (axis < 3); axis++) {
                    if (!held[axis] && ((point[axis] < least[axis]) || (point[axis] > most[axis]))) {
                        point[axis] = Math.Clamp(value: point[axis], min: least[axis], max: most[axis]);
                        held[axis] = true;
                        any = true;
                    }
                }
                if (!any) {
                    break;
                }
                SolveHeld(held: held, point: point);
            }

            return (Math.Clamp(value: point[0], min: least[0], max: most[0]), Math.Clamp(value: point[1], min: least[1], max: most[1]), Math.Clamp(value: point[2], min: least[2], max: most[2]));
        }
        // Solves the mean-biased normal equations for the coordinates not `held`, the held ones fixed at their values in
        // `point`.
        private void SolveHeld(ReadOnlySpan<bool> held, Span<double> point) {
            Span<double> m = [(A00 + MeanBias), A01, A02, A01, (A11 + MeanBias), A12, A02, A12, (A22 + MeanBias)];
            Span<double> r = [(B0 + (MeanBias * Mean.X)), (B1 + (MeanBias * Mean.Y)), (B2 + (MeanBias * Mean.Z))];
            Span<int> free = stackalloc int[3];
            var count = 0;

            for (var axis = 0; (axis < 3); axis++) {
                if (held[axis]) {
                    for (var row = 0; (row < 3); row++) {
                        r[row] -= (m[((3 * row) + axis)] * point[axis]);
                    }
                } else {
                    free[count++] = axis;
                }
            }
            if (count == 1) {
                var a = free[0];

                point[a] = (r[a] / m[((3 * a) + a)]);
            } else if (count == 2) {
                var (a, b) = (free[0], free[1]);
                var (p, q, t) = (m[((3 * a) + a)], m[((3 * a) + b)], m[((3 * b) + b)]);
                var det = ((p * t) - (q * q));

                if (Math.Abs(value: det) > 1e-12) {
                    point[a] = (((r[a] * t) - (q * r[b])) / det);
                    point[b] = (((p * r[b]) - (q * r[a])) / det);
                }
            }
        }
        private static double Residual((double X, double Y, double Z) point, ReadOnlySpan<double> planes) {
            var sum = 0.0;

            for (var plane = 0; (plane < planes.Length); plane += 4) {
                var distance = ((((planes[plane] * point.X) + (planes[(plane + 1)] * point.Y)) + (planes[(plane + 2)] * point.Z)) - planes[(plane + 3)]);

                sum += (distance * distance);
            }

            return sum;
        }
        // The point the segment `from` to `to` leaves the box `low` to `high` at, or `to` within it; `from` lies in the box.
        public static (double X, double Y, double Z) Clip((double X, double Y, double Z) from, (double X, double Y, double Z) to, (double X, double Y, double Z) low, (double X, double Y, double Z) high) {
            var t = 1.0;

            t = Math.Min(val1: t, val2: Reach(from: from.X, high: high.X, low: low.X, to: to.X));
            t = Math.Min(val1: t, val2: Reach(from: from.Y, high: high.Y, low: low.Y, to: to.Y));
            t = Math.Min(val1: t, val2: Reach(from: from.Z, high: high.Z, low: low.Z, to: to.Z));

            return ((from.X + (t * (to.X - from.X))), (from.Y + (t * (to.Y - from.Y))), (from.Z + (t * (to.Z - from.Z))));

            static double Reach(double from, double to, double low, double high) => ((to > high) ? ((high - from) / (to - from)) : ((to < low) ? ((from - low) / (from - to)) : 1.0));
        }
    }
    // The point of a cell beside a convex crease past it (Place), from the cell's in-cell point `held`
    // (CellSolve.Inside): where `held` lies within NearPlane of both faces, a few hundredths of a cell inside the solid
    // beside the crease vertex the neighbour holds (HandOff), it moves onto the plane of the face the crossings'
    // mean lies nearer (`ownFace`, whose crossings give the vertex its normal), so the strip between the two vertices lies
    // on that face rather than folding across the corner; else it keeps to the crossings' side of the crease (OwnSide).
    private static (double X, double Y, double Z) BesideCrease((double X, double Y, double Z) crease, (double X, double Y, double Z) held, (double X, double Y, double Z) mean, int faceA, int faceB, ReadOnlySpan<double> planes, out int ownFace) {
        if (!OnBoth(faceA: faceA, faceB: faceB, planes: planes, point: held)) {
            ownFace = -1;

            return OwnSide(crease: crease, faceA: faceA, faceB: faceB, held: held, mean: mean, planes: planes);
        }

        ownFace = ((Off(face: faceA, planes: planes, point: mean) <= Off(face: faceB, planes: planes, point: mean)) ? faceA : faceB);

        var (nx, ny, nz, d) = (planes[(4 * ownFace)], planes[((4 * ownFace) + 1)], planes[((4 * ownFace) + 2)], planes[((4 * ownFace) + 3)]);
        var off = ((((nx * held.X) + (ny * held.Y)) + (nz * held.Z)) - d);

        return (Math.Clamp(value: (held.X - (off * nx)), min: 0.0, max: 1.0), Math.Clamp(value: (held.Y - (off * ny)), min: 0.0, max: 1.0), Math.Clamp(value: (held.Z - (off * nz)), min: 0.0, max: 1.0));
    }
    // The in-cell point `held` (CellSolve.Inside) of a cell beside a convex crease past it, kept on the side of the crease
    // the cell's crossings hold: where it lies clearly nearer one face's plane (by SolvedDrift) and the crossings' mean
    // clearly nearer the other's (by NearPlane), it has crossed past the neighbour's vertex on the crease and folds the
    // quads they share, and the point is instead where the segment from the mean toward the crease leaves the cell.
    private static (double X, double Y, double Z) OwnSide((double X, double Y, double Z) crease, (double X, double Y, double Z) held, (double X, double Y, double Z) mean, int faceA, int faceB, ReadOnlySpan<double> planes) {
        var (meanA, meanB) = (Off(face: faceA, planes: planes, point: mean), Off(face: faceB, planes: planes, point: mean));
        var (heldA, heldB) = (Off(face: faceA, planes: planes, point: held), Off(face: faceB, planes: planes, point: held));

        return ((((meanA <= meanB) != (heldA <= heldB)) && (Math.Abs(value: (meanA - meanB)) > NearPlane) && (Math.Abs(value: (heldA - heldB)) > SolvedDrift))
            ? CellSolve.Clip(from: mean, high: (1.0, 1.0, 1.0), low: (0.0, 0.0, 0.0), to: crease)
            : held);
    }
    // How far plane `face` of `planes` (nx, ny, nz, d each) passes from the point.
    private static double Off(int face, ReadOnlySpan<double> planes, (double X, double Y, double Z) point) =>
        Math.Abs(value: ((((planes[(4 * face)] * point.X) + (planes[((4 * face) + 1)] * point.Y)) + (planes[((4 * face) + 2)] * point.Z)) - planes[((4 * face) + 3)]));
    // Whether planes `faceA` and `faceB` of `planes` both pass within NearPlane of the point, the distance at which a
    // vertex lies on a plane for its normal (NearNormal): a point on both lies on their crease.
    private static bool OnBoth((double X, double Y, double Z) point, int faceA, int faceB, ReadOnlySpan<double> planes) {
        foreach (var face in (ReadOnlySpan<int>)[faceA, faceB]) {
            if (Math.Abs(value: ((((planes[(4 * face)] * point.X) + (planes[((4 * face) + 1)] * point.Y)) + (planes[((4 * face) + 2)] * point.Z)) - planes[((4 * face) + 3)])) > NearPlane) {
                return false;
            }
        }

        return true;
    }
    // Whether every plane (nx, ny, nz, d) passes within FeatureResidual of the point.
    private static bool Meets(double x, double y, double z, ReadOnlySpan<double> planes) {
        for (var plane = 0; (plane < planes.Length); plane += 4) {
            if (Math.Abs(value: ((((planes[plane] * x) + (planes[(plane + 1)] * y)) + (planes[(plane + 2)] * z)) - planes[(plane + 3)])) > FeatureResidual) {
                return false;
            }
        }

        return true;
    }
    // The two of `planes` (nx, ny, nz, d each) that turn apart most, a crease's two faces, where any two turn by more
    // than the crease angle (CreaseCosine); (-1, -1) where none do.
    private static (int A, int B) Faces(ReadOnlySpan<double> planes) => ExtremePair(planes, 4, out _);

    // Merged patches repeat hundreds of normals. For a fixed first normal, the minimum
    // dot product over the box enclosing all normals is at its opposite corner. Products
    // and sums use the same order as the pair test, so even a tie keeps the first pair.
    private static (int A, int B) ExtremePair(ReadOnlySpan<double> rows, int stride, out double turn) {
        turn = CreaseCosine;
        var faces = (A: -1, B: -1);
        var bounded = rows.Length > 12 * stride;
        double minX = 0, minY = 0, minZ = 0, maxX = 0, maxY = 0, maxZ = 0;
        if (bounded) {
            minX = maxX = rows[0];
            minY = maxY = rows[1];
            minZ = maxZ = rows[2];
            for (var i = stride; i < rows.Length; i += stride) {
                var (x, y, z) = (rows[i], rows[i + 1], rows[i + 2]);
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
                minZ = Math.Min(minZ, z);
                maxZ = Math.Max(maxZ, z);
            }
        }

        for (var a = 0; a + stride < rows.Length; a += stride) {
            var (x, y, z) = (rows[a], rows[a + 1], rows[a + 2]);
            if (bounded) {
                var least = x * (x < 0 ? maxX : minX) + y * (y < 0 ? maxY : minY) + z * (z < 0 ? maxZ : minZ);
                if (least >= turn) { continue; }
                // The preceding identical row considered this entire suffix already.
                if (a > 0 && x == rows[a - stride] && y == rows[a - stride + 1] && z == rows[a - stride + 2]) { continue; }
            }
            for (var b = a + stride; b < rows.Length; b += stride) {
                var cosine = x * rows[b] + y * rows[b + 1] + z * rows[b + 2];
                if (cosine < turn) {
                    turn = cosine;
                    faces = (a / stride, b / stride);
                }
            }
        }
        return faces;
    }
    // Whether every plane faces within the crease angle of plane `faceA` or plane `faceB`, and the crossings' mean
    // `point` lies behind every plane: the planes meet along a convex crease between two faces, whose crossings each lie
    // inside the other face's plane. A third face's planes would meet at a corner, and a concave crease's crossings lie in
    // front of the other face.
    private static bool ConvexCrease((double X, double Y, double Z) point, int faceA, int faceB, ReadOnlySpan<double> planes) {
        for (var plane = 0; (plane < planes.Length); plane += 4) {
            var towardA = (((planes[plane] * planes[(4 * faceA)]) + (planes[(plane + 1)] * planes[((4 * faceA) + 1)])) + (planes[(plane + 2)] * planes[((4 * faceA) + 2)]));
            var towardB = (((planes[plane] * planes[(4 * faceB)]) + (planes[(plane + 1)] * planes[((4 * faceB) + 1)])) + (planes[(plane + 2)] * planes[((4 * faceB) + 2)]));

            if (((towardA < CreaseCosine) && (towardB < CreaseCosine)) ||
                (((((planes[plane] * point.X) + (planes[(plane + 1)] * point.Y)) + (planes[(plane + 2)] * point.Z)) - planes[(plane + 3)]) > 0.0)) {
                return false;
            }
        }

        return true;
    }

    // One smooth face of a two-face crease, fitted in isotropic Euclidean cell coordinates centered at the crossings' mean
    // as a quadratic Monge height patch zeta = c0 + g · xi + 1/2 xi^T K xi over an orthonormal tangent frame (U1, U2, Normal).
    private readonly record struct MongePatch(
        (double X, double Y, double Z) Center,
        (double X, double Y, double Z) U1,
        (double X, double Y, double Z) U2,
        (double X, double Y, double Z) Normal,
        double C0,
        double G1,
        double G2,
        double K11,
        double K12,
        double K22,
        int Representative
    ) {
        public double Evaluate((double X, double Y, double Z) r, out (double X, double Y, double Z) gradient) {
            var (dx, dy, dz) = ((r.X - Center.X), (r.Y - Center.Y), (r.Z - Center.Z));
            var xi1 = (((dx * U1.X) + (dy * U1.Y)) + (dz * U1.Z));
            var xi2 = (((dx * U2.X) + (dy * U2.Y)) + (dz * U2.Z));
            var zeta = (((dx * Normal.X) + (dy * Normal.Y)) + (dz * Normal.Z));
            var h = (C0 + (G1 * xi1) + (G2 * xi2) + (0.5 * (((K11 * xi1) * xi1) + ((2.0 * K12) * (xi1 * xi2)) + ((K22 * xi2) * xi2))));
            var s1 = (G1 + (K11 * xi1) + (K12 * xi2));
            var s2 = (G2 + (K12 * xi1) + (K22 * xi2));

            gradient = (
                (Normal.X - (s1 * U1.X) - (s2 * U2.X)),
                (Normal.Y - (s1 * U1.Y) - (s2 * U2.Y)),
                (Normal.Z - (s1 * U1.Z) - (s2 * U2.Z))
            );
            return (zeta - h);
        }
        public double Distance((double X, double Y, double Z) r) {
            var value = Evaluate(gradient: out var g, r: r);

            return (value / Math.Sqrt(d: (((g.X * g.X) + (g.Y * g.Y)) + (g.Z * g.Z))));
        }
        public bool InDomain((double X, double Y, double Z) r) {
            var (dx, dy, dz) = ((r.X - Center.X), (r.Y - Center.Y), (r.Z - Center.Z));
            var xi1 = (((dx * U1.X) + (dy * U1.Y)) + (dz * U1.Z));
            var xi2 = (((dx * U2.X) + (dy * U2.Y)) + (dz * U2.Z));

            return (((xi1 * xi1) + (xi2 * xi2)) <= 3.0625);
        }
        public (double X, double Y, double Z) Project((double X, double Y, double Z) point, (double X, double Y, double Z) mean, (double X, double Y, double Z) extent, double scale, (double X, double Y, double Z) low, (double X, double Y, double Z) high) {
            var r = ToIsotropic(extent: extent, mean: mean, point: point, scale: scale);

            for (var step = 0; (step < 2); step++) {
                var value = Evaluate(gradient: out var g, r: r);
                var lenSq = (((g.X * g.X) + (g.Y * g.Y)) + (g.Z * g.Z));

                if (lenSq <= 1.0e-12) { break; }
                var factor = (value / lenSq);

                r = ((r.X - (factor * g.X)), (r.Y - (factor * g.Y)), (r.Z - (factor * g.Z)));
            }

            var q = ToUnit(extent: extent, mean: mean, r: r, scale: scale);

            return (Math.Clamp(value: q.X, min: low.X, max: high.X), Math.Clamp(value: q.Y, min: low.Y, max: high.Y), Math.Clamp(value: q.Z, min: low.Z, max: high.Z));
        }
    }

    private static (double X, double Y, double Z) ToIsotropic((double X, double Y, double Z) point, (double X, double Y, double Z) mean, (double X, double Y, double Z) extent, double scale) =>
        ((((point.X - mean.X) * extent.X) / scale), (((point.Y - mean.Y) * extent.Y) / scale), (((point.Z - mean.Z) * extent.Z) / scale));
    private static (double X, double Y, double Z) ToUnit((double X, double Y, double Z) r, (double X, double Y, double Z) mean, (double X, double Y, double Z) extent, double scale) =>
        ((mean.X + ((r.X * scale) / extent.X)), (mean.Y + ((r.Y * scale) / extent.Y)), (mean.Z + ((r.Z * scale) / extent.Z)));
    private static double Past((double X, double Y, double Z) point) =>
        Math.Max(val1: 0.0, val2: (Math.Max(val1: Math.Abs(value: (point.X - 0.5)), val2: Math.Max(val1: Math.Abs(value: (point.Y - 0.5)), val2: Math.Abs(value: (point.Z - 0.5)))) - 0.5));

    // Fits two quadratic Monge patches to a two-face crease's crossings (`crossings`: world-space nx, ny, nz, wx, wy, wz
    // each, aided in curvature by measured 1-ring neighbour crossings `extraCrossings` on the same smooth face) and solves
    // their intersection curve orthogonally nearest `mean`. Returns false for a single smooth curved face, a corner of three
    // or more faces, or any crossing that misses its face's quadratic patch past `tolerance` (max-norm when `rms` is false,
    // root mean square when `rms` is true).
    private static bool TryCurvedCrease(
        ReadOnlySpan<double> crossings,
        ReadOnlySpan<double> extraCrossings,
        (double X, double Y, double Z) low,
        (double X, double Y, double Z) extent,
        (double X, double Y, double Z) mean,
        double tolerance,
        bool rms,
        bool alreadyPlanar,
        out (double X, double Y, double Z) crease,
        out double past,
        out bool convex,
        out bool concave,
        out MongePatch patchA,
        out MongePatch patchB
    ) {
        crease = default;
        past = 0.0;
        convex = false;
        concave = false;
        patchA = default;
        patchB = default;

        var count = (crossings.Length / PlaneStride);
        var scale = (((extent.X + extent.Y) + extent.Z) / 3.0);

        if ((count < 3) || (scale <= 0.0) || (extent.X <= 0.0) || (extent.Y <= 0.0) || (extent.Z <= 0.0)) {
            return false;
        }

        var (seedA, seedB) = ExtremePair(crossings, PlaneStride, out var turn);
        if (seedA < 0) {
            return false;
        }

        var meanWorld = (X: (low.X + (mean.X * extent.X)), Y: (low.Y + (mean.Y * extent.Y)), Z: (low.Z + (mean.Z * extent.Z)));
        var (saX, saY, saZ) = (crossings[(PlaneStride * seedA)], crossings[((PlaneStride * seedA) + 1)], crossings[((PlaneStride * seedA) + 2)]);
        var (sbX, sbY, sbZ) = (crossings[(PlaneStride * seedB)], crossings[((PlaneStride * seedB) + 1)], crossings[((PlaneStride * seedB) + 2)]);
        var tx = ((saY * sbZ) - (saZ * sbY));
        var ty = ((saZ * sbX) - (saX * sbZ));
        var tz = ((saX * sbY) - (saY * sbX));
        var tLenSq = (((tx * tx) + (ty * ty)) + (tz * tz));

        if (tLenSq <= 1.0e-8) {
            return false;
        }

        var invTLen = (1.0 / Math.Sqrt(d: tLenSq));
        var (ux, uy, uz) = ((tx * invTLen), (ty * invTLen), (tz * invTLen));
        var extraCount = (extraCrossings.Length / PlaneStride);

        // A crossing within a gradient tap of the crease blends both faces' normals, turning partway toward the other face:
        // where a 1-ring neighbour crossing in the same normal plane turns further apart, that neighbour holds the unblended
        // face normal and the cell's own crossing is kink-blended.
        for (var e = 0; (e < extraCount); e++) {
            var eAt = (PlaneStride * e);
            var rx = ((extraCrossings[(eAt + 3)] - meanWorld.X) / scale);
            var ry = ((extraCrossings[(eAt + 4)] - meanWorld.Y) / scale);
            var rz = ((extraCrossings[(eAt + 5)] - meanWorld.Z) / scale);

            if ((((rx * rx) + (ry * ry)) + (rz * rz)) > 2.25) { continue; }

            var (enx, eny, enz) = (extraCrossings[eAt], extraCrossings[(eAt + 1)], extraCrossings[(eAt + 2)]);

            if (Math.Abs(value: (((enx * ux) + (eny * uy)) + (enz * uz))) > 0.35) { continue; }

            var dotA = (((enx * saX) + (eny * saY)) + (enz * saZ));
            var dotB = (((enx * sbX) + (eny * sbY)) + (enz * sbZ));

            if ((dotB < (turn - 0.03)) && (dotB >= -0.5) && (dotA >= 0.70) && (dotA > dotB)) {
                (saX, saY, saZ, turn) = (enx, eny, enz, dotB);
            } else if ((dotA < (turn - 0.03)) && (dotA >= -0.5) && (dotB >= 0.70) && (dotB > dotA)) {
                (sbX, sbY, sbZ, turn) = (enx, eny, enz, dotA);
            }
        }
        tx = ((saY * sbZ) - (saZ * sbY));
        ty = ((saZ * sbX) - (saX * sbZ));
        tz = ((saX * sbY) - (saY * sbX));
        tLenSq = (((tx * tx) + (ty * ty)) + (tz * tz));
        if ((tLenSq <= 1.0e-8) || (turn < -0.5)) {
            return false;
        }
        invTLen = (1.0 / Math.Sqrt(d: tLenSq));
        (ux, uy, uz) = ((tx * invTLen), (ty * invTLen), (tz * invTLen));

        var side = ((count <= 64) ? stackalloc sbyte[count] : new sbyte[count]);
        var inCone = ((count <= 64) ? stackalloc bool[count] : new bool[count]);
        var anyInCone = false;

        for (var i = 0; (i < count); i++) {
            var at = (PlaneStride * i);
            var (nx, ny, nz) = (crossings[at], crossings[(at + 1)], crossings[(at + 2)]);
            var towardA = (((nx * saX) + (ny * saY)) + (nz * saZ));
            var towardB = (((nx * sbX) + (ny * sbY)) + (nz * sbZ));
            var alongT = Math.Abs(value: (((nx * ux) + (ny * uy)) + (nz * uz)));
            var alpha = ((towardA - (turn * towardB)) / tLenSq);
            var beta = ((towardB - (turn * towardA)) / tLenSq);

            inCone[i] = ((alongT <= 0.60) && (alpha > 0.0) && (beta > 0.0) && (((alpha > 0.12) && (beta > 0.12)) || (alongT > MaxSlopeResidual)));
            anyInCone |= inCone[i];
            if ((towardA < CreaseCosine) && (towardB < CreaseCosine)) {
                if ((alongT <= 0.60) && (alpha > 0.05) && (beta > 0.05)) {
                    side[i] = 0;
                    continue;
                }
                return false;
            }
            side[i] = ((towardA >= towardB) ? ((sbyte)1) : ((sbyte)-1));
        }

        var seedNormA = (X: saX, Y: saY, Z: saZ);
        var seedNormB = (X: sbX, Y: sbY, Z: sbZ);
        var kinkFaceTolerance = (2.0 * tolerance);
        var tapStep = Math.Max(val1: (scale / 64.0), val2: (1.0 / 8192.0));
        var halfTurnCosine = Math.Sqrt(d: Math.Max(val1: 0.0, val2: (0.5 * (1.0 + turn))));
        var kinkReach = Math.Clamp(value: (((2.0 * 1.7320508075688772 * tapStep * halfTurnCosine) / scale) + kinkFaceTolerance), min: 0.12, max: 0.20);
        var fitted = false;

        static bool OnKink(in MongePatch a, in MongePatch b, (double X, double Y, double Z) r, double onFace, double reach) {
            var dA = Math.Abs(value: a.Distance(r: r));
            var dB = Math.Abs(value: b.Distance(r: r));

            return ((Math.Min(val1: dA, val2: dB) <= onFace) && (Math.Max(val1: dA, val2: dB) <= reach));
        }

        if (anyInCone) {
            var coneSide = ((count <= 64) ? stackalloc sbyte[count] : new sbyte[count]);

            side.CopyTo(destination: coneSide);
            for (var i = 0; (i < count); i++) {
                if (inCone[i]) {
                    coneSide[i] = 0;
                }
            }
            if (TryFitTwoFaces(alreadyPlanar: alreadyPlanar, count: count, crossings: crossings, extraCrossings: extraCrossings, meanWorld: meanWorld, patchA: out patchA, patchB: out patchB, rms: rms, scale: scale, seedA: seedA, seedB: seedB, seedNormA: seedNormA, seedNormB: seedNormB, seedTurn: turn, side: coneSide, tolerance: tolerance)) {
                var validKink = true;

                for (var i = 0; (i < count); i++) {
                    if (coneSide[i] != 0) { continue; }

                    var at = (PlaneStride * i);
                    var r = (X: ((crossings[(at + 3)] - meanWorld.X) / scale), Y: ((crossings[(at + 4)] - meanWorld.Y) / scale), Z: ((crossings[(at + 5)] - meanWorld.Z) / scale));

                    if (!OnKink(a: in patchA, b: in patchB, onFace: kinkFaceTolerance, r: r, reach: kinkReach)) {
                        validKink = false;
                        break;
                    }
                }
                if (validKink) {
                    coneSide.CopyTo(destination: side);
                    fitted = true;
                } else {
                    var anyKeptZero = false;

                    for (var i = 0; (i < count); i++) {
                        if (!inCone[i]) { continue; }

                        var at = (PlaneStride * i);
                        var r = (X: ((crossings[(at + 3)] - meanWorld.X) / scale), Y: ((crossings[(at + 4)] - meanWorld.Y) / scale), Z: ((crossings[(at + 5)] - meanWorld.Z) / scale));

                        if (!OnKink(a: in patchA, b: in patchB, onFace: kinkFaceTolerance, r: r, reach: kinkReach)) {
                            coneSide[i] = side[i];
                        } else {
                            anyKeptZero = true;
                        }
                    }
                    if (anyKeptZero && TryFitTwoFaces(alreadyPlanar: alreadyPlanar, count: count, crossings: crossings, extraCrossings: extraCrossings, meanWorld: meanWorld, patchA: out patchA, patchB: out patchB, rms: rms, scale: scale, seedA: seedA, seedB: seedB, seedNormA: seedNormA, seedNormB: seedNormB, seedTurn: turn, side: coneSide, tolerance: tolerance)) {
                        coneSide.CopyTo(destination: side);
                        fitted = true;
                    }
                }
            }
        }
        if (!fitted && !TryFitTwoFaces(alreadyPlanar: alreadyPlanar, count: count, crossings: crossings, extraCrossings: extraCrossings, meanWorld: meanWorld, patchA: out patchA, patchB: out patchB, rms: rms, scale: scale, seedA: seedA, seedB: seedB, seedNormA: seedNormA, seedNormB: seedNormB, seedTurn: turn, side: side, tolerance: tolerance)) {
            return false;
        }

        var sideTolerance = (2.0 * tolerance);
        var allBehind = true;
        var allInFront = true;
        var crossSum = 0.0;

        for (var i = 0; (i < count); i++) {
            var at = (PlaneStride * i);
            var r = (X: ((crossings[(at + 3)] - meanWorld.X) / scale), Y: ((crossings[(at + 4)] - meanWorld.Y) / scale), Z: ((crossings[(at + 5)] - meanWorld.Z) / scale));

            if (side[i] == 0) {
                if (!OnKink(a: in patchA, b: in patchB, onFace: kinkFaceTolerance, r: r, reach: kinkReach)) {
                    return false;
                }
                continue;
            }

            var otherDist = ((side[i] > 0) ? patchB.Distance(r: r) : patchA.Distance(r: r));

            allBehind &= (otherDist <= sideTolerance);
            allInFront &= (otherDist >= -sideTolerance);
            crossSum += otherDist;
        }

        if (!SolveIntersection(patchA: in patchA, patchB: in patchB, point: out var rStar, reference: (0.0, 0.0, 0.0))) {
            return false;
        }

        crease = ToUnit(extent: extent, mean: mean, r: rStar, scale: scale);
        past = Past(point: crease);
        if ((past > FeatureResidual) && (past <= 0.10)) {
            var rSlide = rStar;
            var creaseSlide = crease;
            var pastSlide = past;

            for (var slide = 0; ((slide < 2) && (pastSlide > FeatureResidual)); slide++) {
                _ = patchA.Evaluate(gradient: out var gA, r: rSlide);
                _ = patchB.Evaluate(gradient: out var gB, r: rSlide);
                var stx = ((gA.Y * gB.Z) - (gA.Z * gB.Y));
                var sty = ((gA.Z * gB.X) - (gA.X * gB.Z));
                var stz = ((gA.X * gB.Y) - (gA.Y * gB.X));
                var stLen = Math.Sqrt(d: (((stx * stx) + (sty * sty)) + (stz * stz)));

                if (stLen <= 1.0e-8) { break; }

                var tan = (X: (stx / stLen), Y: (sty / stLen), Z: (stz / stLen));
                ReadOnlySpan<double> pUnit = [creaseSlide.X, creaseSlide.Y, creaseSlide.Z];
                ReadOnlySpan<double> dUnit = [((tan.X * scale) / extent.X), ((tan.Y * scale) / extent.Y), ((tan.Z * scale) / extent.Z)];
                var sMin = -0.15;
                var sMax = 0.15;

                for (var axis = 0; (axis < 3); axis++) {
                    if (Math.Abs(value: dUnit[axis]) <= 1.0e-9) {
                        if ((pUnit[axis] < 1.0e-3) || (pUnit[axis] > (1.0 - 1.0e-3))) {
                            (sMin, sMax) = (1.0, -1.0);
                            break;
                        }
                    } else {
                        var t0 = ((1.0e-3 - pUnit[axis]) / dUnit[axis]);
                        var t1 = (((1.0 - 1.0e-3) - pUnit[axis]) / dUnit[axis]);

                        if (t0 > t1) { (t0, t1) = (t1, t0); }
                        sMin = Math.Max(val1: sMin, val2: t0);
                        sMax = Math.Min(val1: sMax, val2: t1);
                    }
                }
                if (sMin > sMax) { break; }

                var sTarget = Math.Clamp(value: 0.0, min: sMin, max: sMax);
                var rRef = ((rSlide.X + (sTarget * tan.X)), (rSlide.Y + (sTarget * tan.Y)), (rSlide.Z + (sTarget * tan.Z)));

                if (!SolveIntersection(patchA: in patchA, patchB: in patchB, point: out var rNext, reference: rRef)) { break; }

                var creaseNext = ToUnit(extent: extent, mean: mean, r: rNext, scale: scale);
                var pastNext = Past(point: creaseNext);

                if (pastNext >= pastSlide) { break; }
                (rSlide, creaseSlide, pastSlide) = (rNext, creaseNext, pastNext);
            }
            (rStar, crease, past) = (rSlide, creaseSlide, pastSlide);
        }

        var distBOnA = patchA.Distance(r: patchB.Center);
        var distAOnB = patchB.Distance(r: patchA.Center);

        convex = (allBehind && (crossSum < 0.0) && (distBOnA < 0.0) && (distAOnB < 0.0));
        concave = (allInFront && (crossSum > 0.0) && (distBOnA > 0.0) && (distAOnB > 0.0));
        return true;
    }

    private static bool TryFitTwoFaces(
        ReadOnlySpan<double> crossings,
        ReadOnlySpan<double> extraCrossings,
        int count,
        ReadOnlySpan<sbyte> side,
        (double X, double Y, double Z) meanWorld,
        double scale,
        int seedA,
        int seedB,
        (double X, double Y, double Z) seedNormA,
        (double X, double Y, double Z) seedNormB,
        double seedTurn,
        double tolerance,
        bool rms,
        bool alreadyPlanar,
        out MongePatch patchA,
        out MongePatch patchB
    ) {
        patchA = default;
        patchB = default;
        var (countA, countB) = (0, 0);
        double cax = 0, cay = 0, caz = 0, cbx = 0, cby = 0, cbz = 0;
        double nax = 0, nay = 0, naz = 0, nbx = 0, nby = 0, nbz = 0;

        for (var i = 0; (i < count); i++) {
            if (side[i] == 0) { continue; }

            var at = (PlaneStride * i);
            var (nx, ny, nz) = (crossings[at], crossings[(at + 1)], crossings[(at + 2)]);
            var rx = ((crossings[(at + 3)] - meanWorld.X) / scale);
            var ry = ((crossings[(at + 4)] - meanWorld.Y) / scale);
            var rz = ((crossings[(at + 5)] - meanWorld.Z) / scale);

            if (side[i] > 0) {
                countA++;
                (cax, cay, caz) = ((cax + rx), (cay + ry), (caz + rz));
                (nax, nay, naz) = ((nax + nx), (nay + ny), (naz + nz));
            } else {
                countB++;
                (cbx, cby, cbz) = ((cbx + rx), (cby + ry), (cbz + rz));
                (nbx, nby, nbz) = ((nbx + nx), (nby + ny), (nbz + nz));
            }
        }
        if ((countA == 0) && (countB == 0)) {
            return false;
        }

        if (countA > 0) {
            var lenA = Math.Sqrt(d: (((nax * nax) + (nay * nay)) + (naz * naz)));

            if ((lenA <= 1.0e-12) || !FitPatch(alreadyPlanar: alreadyPlanar, center: ((cax / countA), (cay / countA), (caz / countA)), count: count, crossings: crossings, extraCrossings: extraCrossings, meanWorld: meanWorld, memberCount: countA, minNormalCosine: CreaseCosine, normal: ((nax / lenA), (nay / lenA), (naz / lenA)), otherSeed: seedNormB, ownSeed: seedNormA, patch: out patchA, representative: seedA, scale: scale, seedTurn: seedTurn, side: side, targetSide: 1, tolerance: tolerance)) {
                return false;
            }
        } else if (!FitNeighbourPatch(extraCrossings: extraCrossings, meanWorld: meanWorld, otherSeed: seedNormB, ownSeed: seedNormA, patch: out patchA, representative: seedA, scale: scale, seedTurn: seedTurn, tolerance: tolerance)) {
            return false;
        }

        if (countB > 0) {
            var lenB = Math.Sqrt(d: (((nbx * nbx) + (nby * nby)) + (nbz * nbz)));

            if ((lenB <= 1.0e-12) || !FitPatch(alreadyPlanar: alreadyPlanar, center: ((cbx / countB), (cby / countB), (cbz / countB)), count: count, crossings: crossings, extraCrossings: extraCrossings, meanWorld: meanWorld, memberCount: countB, minNormalCosine: CreaseCosine, normal: ((nbx / lenB), (nby / lenB), (nbz / lenB)), otherSeed: seedNormA, ownSeed: seedNormB, patch: out patchB, representative: seedB, scale: scale, seedTurn: seedTurn, side: side, targetSide: -1, tolerance: tolerance)) {
                return false;
            }
        } else if (!FitNeighbourPatch(extraCrossings: extraCrossings, meanWorld: meanWorld, otherSeed: seedNormA, ownSeed: seedNormB, patch: out patchB, representative: seedB, scale: scale, seedTurn: seedTurn, tolerance: tolerance)) {
            return false;
        }

        if ((((patchA.Normal.X * patchB.Normal.X) + (patchA.Normal.Y * patchB.Normal.Y)) + (patchA.Normal.Z * patchB.Normal.Z)) >= CreaseCosine) {
            return false;
        }

        var errSqSum = 0.0;
        var usedCount = (countA + countB);

        for (var i = 0; (i < count); i++) {
            if (side[i] == 0) { continue; }

            var at = (PlaneStride * i);
            var r = (X: ((crossings[(at + 3)] - meanWorld.X) / scale), Y: ((crossings[(at + 4)] - meanWorld.Y) / scale), Z: ((crossings[(at + 5)] - meanWorld.Z) / scale));
            ref readonly var own = ref ((side[i] > 0) ? ref patchA : ref patchB);
            var heightErr = own.Evaluate(gradient: out _, r: r);

            if (!rms && (Math.Abs(value: heightErr) > tolerance)) {
                return false;
            }
            errSqSum += (heightErr * heightErr);
        }

        return (!rms || (errSqSum <= ((tolerance * tolerance) * usedCount)));
    }

    private static bool FitNeighbourPatch(
        ReadOnlySpan<double> extraCrossings,
        (double X, double Y, double Z) ownSeed,
        (double X, double Y, double Z) otherSeed,
        double seedTurn,
        (double X, double Y, double Z) meanWorld,
        double scale,
        double tolerance,
        int representative,
        out MongePatch patch
    ) {
        patch = default;
        var extraCount = (extraCrossings.Length / PlaneStride);
        var seedMargin = (0.2 * (1.0 - seedTurn));
        var selected = ((extraCount <= 96) ? stackalloc sbyte[extraCount] : new sbyte[extraCount]);
        var memberCount = 0;
        double cx = 0, cy = 0, cz = 0, nx = 0, ny = 0, nz = 0;

        for (var e = 0; (e < extraCount); e++) {
            var at = (PlaneStride * e);
            var (enx, eny, enz) = (extraCrossings[at], extraCrossings[(at + 1)], extraCrossings[(at + 2)]);
            var towardOwn = (((enx * ownSeed.X) + (eny * ownSeed.Y)) + (enz * ownSeed.Z));
            var towardOther = (((enx * otherSeed.X) + (eny * otherSeed.Y)) + (enz * otherSeed.Z));

            if ((towardOwn < 0.92) || ((towardOwn - towardOther) < seedMargin)) { continue; }

            var rx = ((extraCrossings[(at + 3)] - meanWorld.X) / scale);
            var ry = ((extraCrossings[(at + 4)] - meanWorld.Y) / scale);
            var rz = ((extraCrossings[(at + 5)] - meanWorld.Z) / scale);

            if ((((rx * rx) + (ry * ry)) + (rz * rz)) > 2.25) { continue; }
            selected[e] = 1;
            memberCount++;
            (cx, cy, cz) = ((cx + rx), (cy + ry), (cz + rz));
            (nx, ny, nz) = ((nx + enx), (ny + eny), (nz + enz));
        }

        var len = Math.Sqrt(d: (((nx * nx) + (ny * ny)) + (nz * nz)));

        if ((memberCount < 2) || (len <= 1.0e-12)) {
            return false;
        }

        if (!FitPatch(alreadyPlanar: false, center: ((cx / memberCount), (cy / memberCount), (cz / memberCount)), count: extraCount, crossings: extraCrossings, extraCrossings: [], meanWorld: meanWorld, memberCount: memberCount, minNormalCosine: 0.92, normal: ((nx / len), (ny / len), (nz / len)), otherSeed: otherSeed, ownSeed: ownSeed, patch: out patch, representative: representative, scale: scale, seedTurn: seedTurn, side: selected, targetSide: 1, tolerance: tolerance)) {
            return false;
        }

        for (var e = 0; (e < extraCount); e++) {
            if (selected[e] == 0) { continue; }

            var at = (PlaneStride * e);
            var r = (X: ((extraCrossings[(at + 3)] - meanWorld.X) / scale), Y: ((extraCrossings[(at + 4)] - meanWorld.Y) / scale), Z: ((extraCrossings[(at + 5)] - meanWorld.Z) / scale));

            if (Math.Abs(value: patch.Evaluate(gradient: out _, r: r)) > (2.0 * tolerance)) {
                return false;
            }
        }

        return true;
    }

    private static bool FitPatch(
        ReadOnlySpan<double> crossings,
        ReadOnlySpan<double> extraCrossings,
        int count,
        int memberCount,
        sbyte targetSide,
        ReadOnlySpan<sbyte> side,
        double minNormalCosine,
        (double X, double Y, double Z) ownSeed,
        (double X, double Y, double Z) otherSeed,
        double seedTurn,
        double tolerance,
        bool alreadyPlanar,
        (double X, double Y, double Z) center,
        (double X, double Y, double Z) normal,
        (double X, double Y, double Z) meanWorld,
        double scale,
        int representative,
        out MongePatch patch
    ) {
        patch = default;
        var perp = VectorFunctions.Perpendicular(direction: new Vector3(x: ((float)normal.X), y: ((float)normal.Y), z: ((float)normal.Z)));
        var (u1x, u1y, u1z) = (((double)perp.X), ((double)perp.Y), ((double)perp.Z));
        var proj = (((u1x * normal.X) + (u1y * normal.Y)) + (u1z * normal.Z));

        (u1x, u1y, u1z) = ((u1x - (proj * normal.X)), (u1y - (proj * normal.Y)), (u1z - (proj * normal.Z)));
        var u1Len = Math.Sqrt(d: (((u1x * u1x) + (u1y * u1y)) + (u1z * u1z)));

        if (u1Len <= 1.0e-12) {
            return false;
        }

        var u1 = (X: (u1x / u1Len), Y: (u1y / u1Len), Z: (u1z / u1Len));
        var u2 = (
            X: ((normal.Y * u1.Z) - (normal.Z * u1.Y)),
            Y: ((normal.Z * u1.X) - (normal.X * u1.Z)),
            Z: ((normal.X * u1.Y) - (normal.Y * u1.X))
        );
        double g1 = 0, g2 = 0;

        for (var i = 0; (i < count); i++) {
            if (side[i] != targetSide) { continue; }

            var at = (PlaneStride * i);
            var n = (X: crossings[at], Y: crossings[(at + 1)], Z: crossings[(at + 2)]);
            var nz = (((n.X * normal.X) + (n.Y * normal.Y)) + (n.Z * normal.Z));

            if (nz < minNormalCosine) { return false; }
            g1 -= ((((n.X * u1.X) + (n.Y * u1.Y)) + (n.Z * u1.Z)) / nz);
            g2 -= ((((n.X * u2.X) + (n.Y * u2.Y)) + (n.Z * u2.Z)) / nz);
        }
        g1 /= memberCount;
        g2 /= memberCount;

        var c0Init = 0.0;
        double s11 = 0, s12 = 0, s22 = 0, r0 = 0, r1 = 0, r2 = 0;
        var support = memberCount;

        for (var i = 0; (i < count); i++) {
            if (side[i] != targetSide) { continue; }

            var at = (PlaneStride * i);
            var n = (X: crossings[at], Y: crossings[(at + 1)], Z: crossings[(at + 2)]);
            var nz = (((n.X * normal.X) + (n.Y * normal.Y)) + (n.Z * normal.Z));
            var s1 = (-(((n.X * u1.X) + (n.Y * u1.Y)) + (n.Z * u1.Z)) / nz);
            var s2 = (-(((n.X * u2.X) + (n.Y * u2.Y)) + (n.Z * u2.Z)) / nz);
            var ds1 = (s1 - g1);
            var ds2 = (s2 - g2);
            var dx = (((crossings[(at + 3)] - meanWorld.X) / scale) - center.X);
            var dy = (((crossings[(at + 4)] - meanWorld.Y) / scale) - center.Y);
            var dz = (((crossings[(at + 5)] - meanWorld.Z) / scale) - center.Z);
            var xi1 = (((dx * u1.X) + (dy * u1.Y)) + (dz * u1.Z));
            var xi2 = (((dx * u2.X) + (dy * u2.Y)) + (dz * u2.Z));
            var zeta = (((dx * normal.X) + (dy * normal.Y)) + (dz * normal.Z));

            c0Init += (zeta - (0.5 * (((g1 + s1) * xi1) + ((g2 + s2) * xi2))));
            s11 += (xi1 * xi1);
            s12 += (xi1 * xi2);
            s22 += (xi2 * xi2);
            r0 += (xi1 * ds1);
            r1 += ((xi2 * ds1) + (xi1 * ds2));
            r2 += (xi2 * ds2);
        }
        c0Init /= memberCount;

        var extraCount = (extraCrossings.Length / PlaneStride);
        var hermiteTolerance = Math.Max(val1: (2.0 * tolerance), val2: 0.02);
        var seedMargin = (0.2 * (1.0 - seedTurn));

        for (var e = 0; (e < extraCount); e++) {
            var at = (PlaneStride * e);
            var n = (X: extraCrossings[at], Y: extraCrossings[(at + 1)], Z: extraCrossings[(at + 2)]);
            var nz = (((n.X * normal.X) + (n.Y * normal.Y)) + (n.Z * normal.Z));

            if (nz < 0.92) { continue; }

            var towardOwn = (((n.X * ownSeed.X) + (n.Y * ownSeed.Y)) + (n.Z * ownSeed.Z));
            var towardOther = (((n.X * otherSeed.X) + (n.Y * otherSeed.Y)) + (n.Z * otherSeed.Z));

            if ((towardOwn - towardOther) < seedMargin) { continue; }

            var dx = (((extraCrossings[(at + 3)] - meanWorld.X) / scale) - center.X);
            var dy = (((extraCrossings[(at + 4)] - meanWorld.Y) / scale) - center.Y);
            var dz = (((extraCrossings[(at + 5)] - meanWorld.Z) / scale) - center.Z);
            var xi1 = (((dx * u1.X) + (dy * u1.Y)) + (dz * u1.Z));
            var xi2 = (((dx * u2.X) + (dy * u2.Y)) + (dz * u2.Z));

            if (((xi1 * xi1) + (xi2 * xi2)) > 3.0625) { continue; }

            var zeta = (((dx * normal.X) + (dy * normal.Y)) + (dz * normal.Z));
            var s1 = (-(((n.X * u1.X) + (n.Y * u1.Y)) + (n.Z * u1.Z)) / nz);
            var s2 = (-(((n.X * u2.X) + (n.Y * u2.Y)) + (n.Z * u2.Z)) / nz);
            var hermite = ((zeta - c0Init) - (0.5 * (((g1 + s1) * xi1) + ((g2 + s2) * xi2))));

            if (Math.Abs(value: hermite) > hermiteTolerance) { continue; }

            var ds1 = (s1 - g1);
            var ds2 = (s2 - g2);

            s11 += (xi1 * xi1);
            s12 += (xi1 * xi2);
            s22 += (xi2 * xi2);
            r0 += (xi1 * ds1);
            r1 += ((xi2 * ds1) + (xi1 * ds2));
            r2 += (xi2 * ds2);
            support++;
        }

        double k11 = 0, k12 = 0, k22 = 0;

        if (!alreadyPlanar && (support < 2)) {
            return false;
        }
        if (support >= 2) {
            var d0 = (s11 + CurvatureBias);
            var d1 = ((s11 + s22) + (2.0 * CurvatureBias));
            var d2 = (s22 + CurvatureBias);
            var det = (((d0 * d1) * d2) - ((s12 * s12) * (d0 + d2)));

            if (det <= 1.0e-18) { return false; }

            k12 = ((((d0 * d2) * r1) - ((s12 * d2) * r0) - ((s12 * d0) * r2)) / det);
            k11 = ((r0 - (s12 * k12)) / d0);
            k22 = ((r2 - (s12 * k12)) / d2);

            if (((k11 * k11) + (2.0 * (k12 * k12)) + (k22 * k22)) > (MaxPatchCurvature * MaxPatchCurvature)) {
                return false;
            }
        }

        var c0 = 0.0;

        for (var i = 0; (i < count); i++) {
            if (side[i] != targetSide) { continue; }

            var at = (PlaneStride * i);
            var n = (X: crossings[at], Y: crossings[(at + 1)], Z: crossings[(at + 2)]);
            var nz = (((n.X * normal.X) + (n.Y * normal.Y)) + (n.Z * normal.Z));
            var s1 = (-(((n.X * u1.X) + (n.Y * u1.Y)) + (n.Z * u1.Z)) / nz);
            var s2 = (-(((n.X * u2.X) + (n.Y * u2.Y)) + (n.Z * u2.Z)) / nz);
            var dx = (((crossings[(at + 3)] - meanWorld.X) / scale) - center.X);
            var dy = (((crossings[(at + 4)] - meanWorld.Y) / scale) - center.Y);
            var dz = (((crossings[(at + 5)] - meanWorld.Z) / scale) - center.Z);
            var xi1 = (((dx * u1.X) + (dy * u1.Y)) + (dz * u1.Z));
            var xi2 = (((dx * u2.X) + (dy * u2.Y)) + (dz * u2.Z));
            var zeta = (((dx * normal.X) + (dy * normal.Y)) + (dz * normal.Z));
            var err1 = ((g1 + (k11 * xi1) + (k12 * xi2)) - s1);
            var err2 = ((g2 + (k12 * xi1) + (k22 * xi2)) - s2);

            if (((err1 * err1) + (err2 * err2)) > (MaxSlopeResidual * MaxSlopeResidual)) {
                return false;
            }
            c0 += (zeta - (g1 * xi1) - (g2 * xi2) - (0.5 * (((k11 * xi1) * xi1) + ((2.0 * k12) * (xi1 * xi2)) + ((k22 * xi2) * xi2))));
        }
        c0 /= memberCount;

        patch = new MongePatch(
            Center: center,
            U1: u1,
            U2: u2,
            Normal: normal,
            C0: c0,
            G1: g1,
            G2: g2,
            K11: k11,
            K12: k12,
            K22: k22,
            Representative: representative
        );
        return true;
    }

    private static int GatherNeighbourCrossings<TLattice>(TLattice grid, int x, int y, int z, SdfLatticeAxes stride, Span<double> buffer) where TLattice : ISdfContourLattice {
        if (!grid.CrossingNormals) {
            return 0;
        }

        Span<int> cells = [grid.CellsX, grid.CellsY, grid.CellsZ];
        Span<int> baseCoord = [x, y, z];
        var a = (stackalloc int[3]);
        var b = (stackalloc int[3]);
        // A fine cell's neighbours (stride one) on a refined lattice read their crossings only where their coarse cell was
        // measured.
        var factor = ((stride == SdfLatticeAxes.One) ? grid.Refinement : SdfLatticeAxes.One);
        var written = 0;

        for (var axis = 0; (axis < 3); axis++) {
            var u = ((axis + 1) % 3);
            var v = ((axis + 2) % 3);

            for (var i = -1; (i <= 1); i++) {
                var along = (baseCoord[axis] + (i * stride[axis]));

                if ((along < 0) || ((along + stride[axis]) > cells[axis])) { continue; }
                for (var j = -1; (j <= 2); j++) {
                    var uAt = (baseCoord[u] + (j * stride[u]));

                    if ((uAt < 0) || (uAt > cells[u])) { continue; }
                    for (var k = -1; (k <= 2); k++) {
                        if ((i == 0) && (j is 0 or 1) && (k is 0 or 1)) { continue; }

                        var vAt = (baseCoord[v] + (k * stride[v]));

                        if ((vAt < 0) || (vAt > cells[v])) { continue; }
                        a[axis] = along;
                        a[u] = uAt;
                        a[v] = vAt;
                        if ((factor != SdfLatticeAxes.One) && ((a[0] >= cells[0]) || (a[1] >= cells[1]) || (a[2] >= cells[2]) || !grid.Measured(x: (a[0] / factor.X), y: (a[1] / factor.Y), z: (a[2] / factor.Z)))) {
                            continue;
                        }
                        b[0] = a[0];
                        b[1] = a[1];
                        b[2] = a[2];
                        b[axis] = (along + stride[axis]);

                        var first = grid.Inside(corner: grid.Corner(x: a[0], y: a[1], z: a[2]));
                        var second = grid.Inside(corner: grid.Corner(x: b[0], y: b[1], z: b[2]));

                        if (first == second) { continue; }
                        if ((written + PlaneStride) > buffer.Length) { return written; }

                        var t = grid.Crossing(index: out var crossingIndex, axis: axis, length: stride[axis], x: a[0], y: a[1], z: a[2]);

                        if (crossingIndex < 0) { continue; }

                        var px = (a[0] + ((axis == 0) ? (t * stride[axis]) : 0.0));
                        var py = (a[1] + ((axis == 1) ? (t * stride[axis]) : 0.0));
                        var pz = (a[2] + ((axis == 2) ? (t * stride[axis]) : 0.0));
                        var (wx, wy, wz) = grid.World(x: px, y: py, z: pz);

                        if (!grid.TryCrossingNormal(index: crossingIndex, nx: out var nx, ny: out var ny, nz: out var nz, wx: wx, wy: wy, wz: wz)) {
                            continue;
                        }

                        buffer[written] = nx;
                        buffer[(written + 1)] = ny;
                        buffer[(written + 2)] = nz;
                        buffer[(written + 3)] = wx;
                        buffer[(written + 4)] = wy;
                        buffer[(written + 5)] = wz;
                        written += PlaneStride;
                    }
                }
            }
        }

        return written;
    }

    private static bool SolveIntersection(in MongePatch patchA, in MongePatch patchB, (double X, double Y, double Z) reference, out (double X, double Y, double Z) point) {
        var r = reference;

        for (var step = 0; (step < 5); step++) {
            var fA = patchA.Evaluate(gradient: out var gA, r: r);
            var fB = patchB.Evaluate(gradient: out var gB, r: r);
            var tx = ((gA.Y * gB.Z) - (gA.Z * gB.Y));
            var ty = ((gA.Z * gB.X) - (gA.X * gB.Z));
            var tz = ((gA.X * gB.Y) - (gA.Y * gB.X));
            var det = (((tx * tx) + (ty * ty)) + (tz * tz));

            if (det < 1.0e-8) {
                point = default;
                return false;
            }

            var invLen = (1.0 / Math.Sqrt(d: det));
            var tangent = (X: (tx * invLen), Y: (ty * invLen), Z: (tz * invLen));
            var aa = (((gA.X * gA.X) + (gA.Y * gA.Y)) + (gA.Z * gA.Z));
            var ab = (((gA.X * gB.X) + (gA.Y * gB.Y)) + (gA.Z * gB.Z));
            var bb = (((gB.X * gB.X) + (gB.Y * gB.Y)) + (gB.Z * gB.Z));
            var alpha = (((ab * fB) - (bb * fA)) / det);
            var beta = (((ab * fA) - (aa * fB)) / det);
            var gamma = -((((r.X - reference.X) * tangent.X) + ((r.Y - reference.Y) * tangent.Y)) + ((r.Z - reference.Z) * tangent.Z));

            r = (
                (r.X + (alpha * gA.X) + (beta * gB.X) + (gamma * tangent.X)),
                (r.Y + (alpha * gA.Y) + (beta * gB.Y) + (gamma * tangent.Y)),
                (r.Z + (alpha * gA.Z) + (beta * gB.Z) + (gamma * tangent.Z))
            );
            if ((((r.X * r.X) + (r.Y * r.Y)) + (r.Z * r.Z)) > 6.25) {
                point = default;
                return false;
            }
        }
        if ((Math.Abs(value: patchA.Distance(r: r)) > 1.0e-5) || (Math.Abs(value: patchB.Distance(r: r)) > 1.0e-5) ||
            !patchA.InDomain(r: r) || !patchB.InDomain(r: r)) {
            point = default;
            return false;
        }

        _ = patchA.Evaluate(gradient: out var gFinalA, r: r);
        _ = patchB.Evaluate(gradient: out var gFinalB, r: r);
        var dotG = (((gFinalA.X * gFinalB.X) + (gFinalA.Y * gFinalB.Y)) + (gFinalA.Z * gFinalB.Z));
        var lenSqA = (((gFinalA.X * gFinalA.X) + (gFinalA.Y * gFinalA.Y)) + (gFinalA.Z * gFinalA.Z));
        var lenSqB = (((gFinalB.X * gFinalB.X) + (gFinalB.Y * gFinalB.Y)) + (gFinalB.Z * gFinalB.Z));

        if (((dotG >= 0.0) && ((dotG * dotG) >= ((CreaseCosine * CreaseCosine) * (lenSqA * lenSqB)))) ||
            ((dotG < 0.0) && ((dotG * dotG) > (0.25 * (lenSqA * lenSqB))))) {
            point = default;
            return false;
        }

        point = r;
        return true;
    }

    private static (double X, double Y, double Z) BesideCurvedCrease((double X, double Y, double Z) crease, (double X, double Y, double Z) held, (double X, double Y, double Z) mean, (double X, double Y, double Z) extent, double scale, (double X, double Y, double Z) low, (double X, double Y, double Z) high, in MongePatch patchA, in MongePatch patchB, out int ownFace) {
        var rHeld = ToIsotropic(extent: extent, mean: mean, point: held, scale: scale);

        if ((Math.Abs(value: patchA.Distance(r: rHeld)) > NearPlane) || (Math.Abs(value: patchB.Distance(r: rHeld)) > NearPlane)) {
            ownFace = -1;
            return OwnCurvedSide(crease: crease, extent: extent, held: held, high: high, low: low, mean: mean, patchA: patchA, patchB: patchB, scale: scale);
        }

        var pickA = (Math.Abs(value: patchA.Distance(r: (0.0, 0.0, 0.0))) <= Math.Abs(value: patchB.Distance(r: (0.0, 0.0, 0.0))));
        ref readonly var chosen = ref (pickA ? ref patchA : ref patchB);

        ownFace = chosen.Representative;
        return chosen.Project(extent: extent, high: high, low: low, mean: mean, point: held, scale: scale);
    }

    private static (double X, double Y, double Z) OwnCurvedSide((double X, double Y, double Z) crease, (double X, double Y, double Z) held, (double X, double Y, double Z) mean, (double X, double Y, double Z) extent, double scale, (double X, double Y, double Z) low, (double X, double Y, double Z) high, in MongePatch patchA, in MongePatch patchB) {
        var (meanA, meanB) = (Math.Abs(value: patchA.Distance(r: (0.0, 0.0, 0.0))), Math.Abs(value: patchB.Distance(r: (0.0, 0.0, 0.0))));
        var rHeld = ToIsotropic(extent: extent, mean: mean, point: held, scale: scale);
        var (heldA, heldB) = (Math.Abs(value: patchA.Distance(r: rHeld)), Math.Abs(value: patchB.Distance(r: rHeld)));

        return ((((meanA <= meanB) != (heldA <= heldB)) && (Math.Abs(value: (meanA - meanB)) > NearPlane) && (Math.Abs(value: (heldA - heldB)) > SolvedDrift))
            ? CellSolve.Clip(from: mean, high: high, low: low, to: crease)
            : held);
    }
    // The cube edge of a cell that a lattice edge along `axis` is, from the edge's offsets (u, v) within the cell along the
    // two axes after `axis` in x, y, z order: the x edges are 0 to 3, the y edges 4 to 7 and the z edges 8 to 11, in
    // CellEdges order, each ordered by its offsets in the two axes it does not run along.
    private static int EdgeIndex(int axis, int u, int v) => (axis switch {
        0 => (u + (2 * v)),
        1 => (4 + (v + (2 * u))),
        _ => (8 + (u + (2 * v))),
    });
    // One quad per sign-changing lattice edge whose four surrounding cells all lie in the lattice. The cells around an
    // edge along axis a are visited counter-clockwise about +a, which faces +a; the quad is reversed when the edge runs
    // from outside to inside, so every quad faces out of the surface. Each cell lends the vertex of the patch the edge
    // belongs to (`cellVertices`, its crossed cells' topologies and first vertices). The edges are the lattice's crossing
    // edges in the order a walk over every edge meets them (CoarseEdges). It runs as steps, a few thousand edges a step,
    // and leaves the quads, copied to `products`, in `connected` once it ends.
    private static IEnumerable<bool> Connect<TLattice>(TLattice grid, RentedScope? products, OwnedLongMap<(ushort Topology, int Vertex)> cellVertices, StrongBox<(Memory<int> Quads, Memory<long> QuadCorners, Memory<sbyte> QuadAxes)> connected) where TLattice : ISdfContourLattice {
        var cells = new SdfLatticeAxes(X: grid.CellsX, Y: grid.CellsY, Z: grid.CellsZ);
        using var edges = new OwnedBuffer<long>(allocator: grid.Allocator, observer: grid.Workspace);

        foreach (var _ in CoarseEdges(factor: SdfLatticeAxes.One, grid: grid, into: edges)) { yield return false; }

        using var quads = new OwnedBuffer<int>(allocator: grid.Allocator, capacity: (4 * edges.Length), observer: grid.Workspace);
        using var quadCorners = new OwnedBuffer<long>(allocator: grid.Allocator, capacity: edges.Length, observer: grid.Workspace);
        using var quadAxes = new OwnedBuffer<sbyte>(allocator: grid.Allocator, capacity: edges.Length, observer: grid.Workspace);

        // Joins the cells around the listed edges from `start` to `end`.
        void Join(int start, int end) {
            Span<int> ring = stackalloc int[4];
            Span<int> at = stackalloc int[3];
            Span<int> cell = stackalloc int[3];

            for (var listed = start; (listed < end); listed++) {
                var (axis, i, j, k) = CoarseEdge(cells: cells, place: edges[listed]);
                var u = ((axis + 1) % 3);
                var v = ((axis + 2) % 3);

                at[axis] = i;
                at[u] = j;
                at[v] = k;

                var firstCorner = grid.Corner(x: at[0], y: at[1], z: at[2]);
                var first = false;
                at[axis] = (i + 1);
                var secondCorner = grid.Corner(x: at[0], y: at[1], z: at[2]);

                var complete = true;

                for (var corner = 0; (corner < 4); corner++) {
                    cell[axis] = i;
                    cell[u] = (j - (((corner == 0) || (corner == 3)) ? 1 : 0));
                    cell[v] = (k - ((corner < 2) ? 1 : 0));

                    var index = (cell[0] + (cells[0] * (cell[1] + (cells[1] * cell[2]))));
                    var patch = (cellVertices.TryGetValue(key: index, value: out var crossed) ? PatchOfEdge[crossed.Topology][EdgeIndex(axis: axis, u: (j - cell[u]), v: (k - cell[v]))] : -1);
                    if (corner == 0) { first = (crossed.Topology & (1 << ((1 << u) | (1 << v)))) != 0; }

                    ring[corner] = ((patch < 0) ? -1 : (crossed.Vertex + patch));
                    complete &= (ring[corner] >= 0);
                }

                if (!complete) {
                    continue;
                }

                for (var corner = 0; (corner < 4); corner++) {
                    quads.Add(item: ring[(first ? corner : (3 - corner))]);
                }

                quadCorners.Add(item: (first ? secondCorner : firstCorner));
                quadAxes.Add(item: SdfContourFacing.Axis(axis: axis, rising: first));
            }
        }

        for (var start = 0; (start < edges.Length); start += ResumeItems) {
            Join(end: Math.Min(val1: edges.Length, val2: (start + ResumeItems)), start: start);
            yield return false;
        }

        connected.Value = (RentedScope.Copy<int>(products, quads.GetSpan()), RentedScope.Copy<long>(products, quadCorners.GetSpan()), RentedScope.Copy<sbyte>(products, quadAxes.GetSpan()));
    }

    // Lists the coarse edges a pass over whole cells' rings reads (Connect, ExtractRefined's coarse edges), as their places
    // in a walk over every coarse edge that has a cell on each side across both other axes (CoarseEdge): by axis, then
    // the second axis after it, the first, and along the edge, ascending, so a pass over them emits its quads in that
    // walk's order. They are the lattice's crossing edges one coarse cell long: a key so marked, or on an axis the
    // refinement leaves unsplit a unit key on the coarse lines. A sign-changing coarse edge whose four cells contour
    // whole is a crossing edge of each of them, since the lattice lists every sign-changing edge of every whole cell it
    // crosses, so no edge such a pass would emit a quad for is missed; a listed edge the pass would not emit is passed by
    // there as the walk passed it. It runs as steps, a few thousand crossing keys a step and then the sort's (Sort).
    private static IEnumerable<bool> CoarseEdges<TLattice>(TLattice grid, SdfLatticeAxes factor, OwnedBuffer<long> into) where TLattice : ISdfContourLattice {
        var coarse = new SdfLatticeAxes(X: (grid.CellsX / factor.X), Y: (grid.CellsY / factor.Y), Z: (grid.CellsZ / factor.Z));
        var keyCount = grid.CrossingKeys.Length;

        // Lists the coarse edges among the crossing keys from `start` to `end`.
        void List(int start, int end) {
            var keys = grid.CrossingKeys;
            Span<int> at = stackalloc int[3];

            for (var listed = start; (listed < end); listed++) {
                var key = keys[listed];
                var axis = ((int)((key >> 1) % 3L));

                if (((key & 1L) == 0L) && (factor[axis] != 1)) { continue; }

                var (u, v) = (((axis + 1) % 3), ((axis + 2) % 3));

                (at[0], at[1], at[2]) = grid.Coordinates(corner: (key / 6L));
                if (((at[axis] % factor[axis]) != 0) || ((at[u] % factor[u]) != 0) || ((at[v] % factor[v]) != 0)) { continue; }

                var (i, j, k) = ((at[axis] / factor[axis]), (at[u] / factor[u]), (at[v] / factor[v]));

                if ((j < 1) || (j >= coarse[u]) || (k < 1) || (k >= coarse[v]) || (i >= coarse[axis])) { continue; }
                into.Add(item: ((((((long)axis * coarse[v]) + k) * coarse[u]) + j) * coarse[axis]) + i);
            }
        }

        into.Resize(length: 0, clear: false, preserve: false);
        for (var start = 0; (start < keyCount); start += ResumeItems) {
            List(end: Math.Min(val1: keyCount, val2: (start + ResumeItems)), start: start);
            yield return false;
        }
        foreach (var _ in SortEdges(allocator: grid.Allocator, observer: grid.Workspace, values: into)) { yield return false; }
    }

    // The values one step of Sort sorts whole before it merges them.
    private const int SortRun = 4096;

    // Edge keys are non-negative even for the largest virtual lattices. Use the same stable byte
    // passes as RadixSort, sliced so neither counting nor scattering monopolizes a worker. A high
    // byte shared by all keys needs no scatter. When every key fits in 32 bits, four passes suffice.
    internal static IEnumerable<bool> SortEdges(OwnedBuffer<long> values, IAllocator? allocator, IAllocationObserver? observer) {
        var count = values.Length;
        if (count <= SortRun) {
            values.GetSpan().Sort();
            yield break;
        }
        using var scratch = OwnedBuffer<long>.OfLength(allocator: allocator, clear: false, length: count, observer: observer);
        using var buckets = OwnedBuffer<int>.OfLength(allocator: allocator, clear: false, length: RadixSort.Buckets, observer: observer);
        var (from, to) = (values, scratch);
        for (var shift = 0; shift < 64; shift += RadixSort.DigitBits) {
            buckets.GetSpan().Clear();
            long used = 0;
            for (var first = 0; first < count;) {
                var length = Math.Min(SortRun, count - first);
                used |= Count(from.AsSpan(first, length), buckets.GetSpan(), shift);
                first += length;
                yield return false;
            }

            if (buckets[Digit(from[0], shift)] != count) {
                _ = PrefixSum.Exclusive(buckets.GetSpan(), buckets.GetSpan());
                for (var first = 0; first < count;) {
                    var length = Math.Min(SortRun, count - first);
                    Scatter(from.AsSpan(first, length), to.GetSpan(), buckets.GetSpan(), shift);
                    first += length;
                    yield return false;
                }
                (from, to) = (to, from);
            }
            if (used < RadixSort.Buckets) { break; }
        }
        if (from != values) {
            for (var first = 0; first < count;) {
                var length = Math.Min(SortRun, count - first);
                from.AsSpan(first, length).CopyTo(values.AsSpan(first, length));
                first += length;
                yield return false;
            }
        }

        static int Digit(long key, int shift) => (int)((key >> shift) & (RadixSort.Buckets - 1));
        static long Count(ReadOnlySpan<long> keys, Span<int> counts, int shift) {
            long bits = 0;
            foreach (var key in keys) {
                counts[Digit(key, shift)]++;
                bits |= key;
            }
            return bits >> shift;
        }
        static void Scatter(ReadOnlySpan<long> keys, Span<long> target, Span<int> offsets, int shift) {
            foreach (var key in keys) { target[offsets[Digit(key, shift)]++] = key; }
        }
    }

    // Sorts arbitrary comparable values in whole runs, then merges the runs pairwise as steps.
    internal static IEnumerable<bool> Sort<T>(OwnedBuffer<T> values, IAllocator? allocator, IAllocationObserver? observer) where T : unmanaged, IComparable<T> {
        var count = values.Length;

        for (var start = 0; (start < count); start += SortRun) {
            values.AsSpan(length: Math.Min(val1: SortRun, val2: (count - start)), start: start).Sort();
            yield return false;
        }
        if (count <= SortRun) { yield break; }

        using var scratch = OwnedBuffer<T>.OfLength(allocator: allocator, clear: false, length: count, observer: observer);
        var (from, to) = (values, scratch);

        for (var width = ((long)SortRun); (width < count); width *= 2L) {
            for (var low = 0L; (low < count); low += (2L * width)) {
                var middle = ((int)Math.Min(val1: count, val2: (low + width)));
                var high = ((int)Math.Min(val1: count, val2: (low + (2L * width))));
                var (left, right, next) = (((int)low), middle, ((int)low));

                while (next < high) {
                    (left, right, next) = MergeRuns(from: from.GetSpan(), high: high, left: left, middle: middle, most: ResumeItems, next: next, right: right, to: to.GetSpan());
                    yield return false;
                }
            }
            (from, to) = (to, from);
        }
        if (!ReferenceEquals(objA: from, objB: values)) {
            for (var start = 0; start < count; start += 4096) {
                var length = Math.Min(4096, count - start);
                from.AsSpan(start, length).CopyTo(values.AsSpan(start, length));
                yield return false;
            }
        }
    }
    // Merges up to `most` more values of the sorted runs from[left..middle) and from[right..high) into to[next..), and
    // returns where each run and the output then stand.
    private static (int Left, int Right, int Next) MergeRuns<T>(ReadOnlySpan<T> from, Span<T> to, int left, int middle, int right, int high, int next, int most) where T : unmanaged, IComparable<T> {
        var stop = Math.Min(val1: high, val2: (next + most));

        for (; (next < stop); next++) {
            to[next] = (((right >= high) || ((left < middle) && (from[left].CompareTo(from[right]) <= 0))) ? from[left++] : from[right++]);
        }

        return (left, right, next);
    }
    // The coarse edge at a place CoarseEdges lists, in a lattice of `cells` coarse cells along each axis: its axis, its
    // coarse cell along that axis, and its coarse corner along the two axes after it.
    private static (int Axis, int I, int J, int K) CoarseEdge(SdfLatticeAxes cells, long place) {
        var span = (((long)cells[0] * cells[1]) * cells[2]);
        var axis = ((int)(place / span));
        var (u, v) = (((axis + 1) % 3), ((axis + 2) % 3));
        var rest = (place - (axis * span));
        var i = ((int)(rest % cells[axis]));
        var j = ((int)((rest / cells[axis]) % cells[u]));
        var k = ((int)(rest / ((long)cells[axis] * cells[u])));

        return (axis, i, j, k);
    }
}
