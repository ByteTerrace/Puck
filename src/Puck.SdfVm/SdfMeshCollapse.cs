using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

/// <summary>
/// The bake's coarser levels of detail (<see cref="SdfMesh.Levels"/>): a merged mesh (<see cref="SdfMeshPlanarMerge"/>)
/// simplified by half-edge collapse, each collapse moving one place's vertices onto a neighbouring place's, so every
/// level draws vertices at the mesh's own places, each with a normal one of the mesh's own vertices has, and no position
/// is made or moved.
/// <para>Collapses are tried cheapest first by the quadric of the planes about each place, with the planes along creases
/// and material edges weighted so those simplify last, and are taken only where every vertex of the mesh's own triangles
/// stays within the level's error of a triangle of its own material whose interpolated normal there is within the level's
/// angle of its own, every vertex and edge midpoint of a crease or material edge stays within it of that line as the
/// level draws it, and every new triangle's centroid and edge midpoints stay within it of the surface of their material
/// it replaces (with what that surface had strayed already), so a triangle no vertex needs, one cutting through a thin
/// rod, is measured too. Those distances are measured, never estimated, and the level records the largest
/// (<see cref="SdfMeshLevel.Error"/>), which the draws' level choice projects (<see cref="SdfMeshDetail"/>). A vertex whose
/// distance along the mesh to a sharp turn of its surface (a crease, or an edge whose ends' normals part by more than
/// <see cref="SharpDegrees"/>) is under the level's error keeps only the distance bound: where the level is drawn that
/// error is under a pixel, so the vertex's normal shades no pixel of its own (the side wall of a plate thinner than the
/// error, the rim of a leaf). A place on one crease slides only along it, with each side keeping its own vertices, and a
/// place on material edges only along them; a corner where three or more faces meet slides along any of its creases, each
/// side of the crease keeping its own vertices and each other face taking the neighbour's vertex whose normal lies within
/// the level's angle of its own, or, where the neighbour has none, a vertex made at the neighbour's place with its own
/// normal (<see cref="SdfMesh.VertexCount"/> grows by those; the mesh's own triangles name none of them). So a plate whose
/// thickness is under a level's error closes to a card whose two faces keep their own normals, and a box's corner stays
/// where it was until its faces' samples allow it to move. A place on the mesh's open edge, and one whose triangles do
/// not close one ring about it, never move, so neighbouring meshes keep meeting edge for edge. No collapse turns a
/// triangle to face away from its vertices' normals, which the opaque pass's back-face cull would show as a hole.</para>
/// <para>A mesh at least <see cref="ClusterExtent"/> long with enough triangles is drawn in clusters
/// (<see cref="SdfMesh.Clusters"/>): its own triangles are reordered cluster by cluster, every place two clusters share is
/// held for the first <see cref="ClusteredRuns"/> runs (one door, the collapser's kind of a place), so each of those levels
/// lies cluster by cluster too and any mix of them meets edge for edge, and the later runs collapse the mesh whole. The
/// levels and clusters are a pure function of the mesh, and presentation alone.</para>
/// </summary>
public static class SdfMeshCollapse {
    /// <summary>The share of a mesh's contour cell (<see cref="SdfMesh.BakeCell"/>, its largest side) each coarser level's
    /// vertices stay within, finest first: one level each doubling of the error from a quarter of the cell to 32 cells. A
    /// draw takes the coarsest level whose error projects under a pixel or a texel (<see cref="SdfMeshDetail"/>), so each
    /// copy of a shared mesh draws the level its own distance needs: a level every doubling leaves a draw at most twice
    /// as fine as its pixel asks, where a chain with wider steps draws a copy several times the distance of the one its
    /// level was made for at that level's triangles. The levels to two cells serve the views that resolve the mesh's own
    /// tier; the coarser ones serve views far smaller than the one its tier was demanded for (a far copy, a screen a few
    /// dozen pixels high, a shadow texel metres across).</summary>
    public static ReadOnlySpan<float> CellShares => [0.25f, 0.5f, 1f, 2f, 4f, 8f, 16f, 32f];
    /// <summary>The angle, in degrees, each level's interpolated normal at a vertex's nearest point stays within of the
    /// vertex's own normal, finest first, one for each of <see cref="CellShares"/>: 2 degrees at a quarter cell, 6 at two
    /// cells, 15 at eight and 30 at 32, and between those geometric in the error.</summary>
    public static ReadOnlySpan<float> NormalDegrees => [2f, 2.88f, 4.16f, 6f, 9.49f, 15f, 21.2f, 30f];
    /// <summary>The normal angle, in degrees, the levels a view resolving the mesh's own tier takes stay within: the
    /// two-cell level's, which the field levels' witnesses hold too (<see cref="SdfMeshFieldLevels"/>).</summary>
    public static float ResolvedDegrees => NormalDegrees[(ResolvedLevels - 1)];
    /// <summary>The levels a view resolving the mesh's own tier takes, finest first (<see cref="CellShares"/>): those to two
    /// cells.</summary>
    public const int ResolvedLevels = 4;

    /// <summary>The most of the next finer level's triangles a level keeps and still is made: one that saves less is not
    /// worth its region words.</summary>
    public const float KeptShare = 0.75f;

    // How much heavier a crease's or a material edge's planes weigh than a face's, so those collapse last.
    private const double FeatureWeight = 8.0;
    // The least cosine between a collapsed triangle's normal and its own before: a collapse that turns a triangle further
    // is refused, so no triangle folds over.
    private const double FlipCosine = 0.2;
    // The most passes a level takes, and the least share of the places it still holds a pass must collapse for another to
    // follow.
    private const int MaxPasses = 48;
    private const int TailShare = 512;
    // A level's passes each remove a shrinking share of what the pass before removed. The stop (Collapser.Short) projects
    // what the rest of a level removes from the last two passes, never shrinking slower than ShortRatio a pass, and stops
    // the level only when ShortMargin times that projection, plus ShortSlack triangles, still leaves it above KeptShare.
    // The values stop no level that went on to be kept in pass traces of the official world's meshes; a level stopped
    // wrongly costs the chain that level, never a bound, since every kept level measures its own error.
    private const double ShortRatio = 0.75;
    private const double ShortMargin = 2.0;
    private const double ShortSlack = 32.0;
    /// <summary>The angle, in degrees, by which the normals at a crease's copies or at an edge's two ends must part for the
    /// surface to turn sharply there: a vertex nearer such a turn, along the mesh, than a level's error keeps that level's
    /// distance bound but not its normal bound (<see cref="SdfMeshCollapse"/>).</summary>
    public const float SharpDegrees = 45f;

    /// <summary>Counts the levels the collapse ran, one an error budget a mesh was collapsed to.</summary>
    public static readonly WorkKind Runs = new(name: "sdf.collapse.runs", unit: "levels", workClass: WorkClass.Pacing);
    /// <summary>Counts the levels a mesh kept (<see cref="KeptShare"/>), a part of <see cref="Runs"/>.</summary>
    public static readonly WorkKind Kept = new(name: "sdf.collapse.kept", unit: "levels", workClass: WorkClass.Pacing);
    /// <summary>Counts the collapse's passes, each of which prices every place that may move.</summary>
    public static readonly WorkKind Passes = new(name: "sdf.collapse.passes", unit: "passes", workClass: WorkClass.Pacing);
    /// <summary>Counts the passes of the levels a mesh did not keep (<see cref="KeptShare"/>), a part of
    /// <see cref="Passes"/>: those a level ran before it was stopped (<see cref="Stopped"/>) or ended above its kept
    /// share. Its collapses stand for the next level, which continues from them.</summary>
    public static readonly WorkKind DroppedPasses = new(name: "sdf.collapse.dropped-passes", unit: "passes", workClass: WorkClass.Pacing);
    /// <summary>Counts the levels stopped after a pass whose projection showed they would end above their kept share
    /// (<see cref="KeptShare"/>), a part of the levels not kept: each pays no further pass, and the next level continues
    /// from where it stopped.</summary>
    public static readonly WorkKind Stopped = new(name: "sdf.collapse.stopped", unit: "levels", workClass: WorkClass.Pacing);
    /// <summary>Counts the places those passes priced.</summary>
    public static readonly WorkKind Priced = new(name: "sdf.collapse.priced", unit: "places", workClass: WorkClass.Pacing);
    /// <summary>Counts the collapses tried: an edge measured against every bound a level holds, refused or taken.</summary>
    public static readonly WorkKind Tried = new(name: "sdf.collapse.tried", unit: "edges", workClass: WorkClass.Pacing);
    /// <summary>Counts the collapses taken, a part of <see cref="Tried"/>.</summary>
    public static readonly WorkKind Taken = new(name: "sdf.collapse.taken", unit: "edges", workClass: WorkClass.Pacing);
    /// <summary>Counts the places a pass left out because every target's kept refusal still stood (the collapser's quiet
    /// places), beside <see cref="Priced"/>, the places it listed.</summary>
    public static readonly WorkKind Quiet = new(name: "sdf.collapse.quiet", unit: "places", workClass: WorkClass.Pacing);
    /// <summary>Counts the surface samples the collapses tried listed from their source fans to measure.</summary>
    public static readonly WorkKind Listed = new(name: "sdf.collapse.listed", unit: "samples", workClass: WorkClass.Pacing);
    /// <summary>Counts the surface samples the collapses tried measured against their laid-out triangles.</summary>
    public static readonly WorkKind Measured = new(name: "sdf.collapse.measured", unit: "samples", workClass: WorkClass.Pacing);
    /// <summary>Counts the corners whose vertex at the neighbour the collapses tried chose by walking the neighbour's fan
    /// for the nearest normal.</summary>
    public static readonly WorkKind Copies = new(name: "sdf.collapse.copies", unit: "corners", workClass: WorkClass.Pacing);
    /// <summary>Counts the tries refused by the edge's shape, which would leave no closed ring of triangles about the
    /// neighbour, a part of <see cref="Tried"/>.</summary>
    public static readonly WorkKind RefusedShape = new(name: "sdf.collapse.refused-shape", unit: "edges", workClass: WorkClass.Pacing);
    /// <summary>Counts the tries refused because a triangle would fold over, vanish or thin to a sliver, a part of
    /// <see cref="Tried"/>.</summary>
    public static readonly WorkKind RefusedFold = new(name: "sdf.collapse.refused-fold", unit: "edges", workClass: WorkClass.Pacing);
    /// <summary>Counts the tries refused because a triangle would turn away from, or part too far from, its vertices'
    /// normals, a part of <see cref="Tried"/>.</summary>
    public static readonly WorkKind RefusedFacing = new(name: "sdf.collapse.refused-facing", unit: "edges", workClass: WorkClass.Pacing);
    /// <summary>Counts the tries refused by the link test (the place and its neighbour share a third neighbour), a part
    /// of <see cref="Tried"/>.</summary>
    public static readonly WorkKind RefusedLinks = new(name: "sdf.collapse.refused-links", unit: "edges", workClass: WorkClass.Pacing);
    /// <summary>Counts the tries refused by a surface sample no laid-out triangle holds within the level's bounds, a part
    /// of <see cref="Tried"/>.</summary>
    public static readonly WorkKind RefusedSamples = new(name: "sdf.collapse.refused-samples", unit: "edges", workClass: WorkClass.Pacing);
    /// <summary>Counts the tries refused by a crease or material line point the level draws too far off, a part of
    /// <see cref="Tried"/>.</summary>
    public static readonly WorkKind RefusedLines = new(name: "sdf.collapse.refused-lines", unit: "edges", workClass: WorkClass.Pacing);
    /// <summary>Counts the tries refused by a new triangle straying too far from the surface it replaces, a part of
    /// <see cref="Tried"/>.</summary>
    public static readonly WorkKind RefusedStrays = new(name: "sdf.collapse.refused-strays", unit: "edges", workClass: WorkClass.Pacing);
    /// <summary>Gets the collapse's work, process-wide: what building every baked mesh's levels costs, counted, never timed.</summary>
    public static WorkCounterSet ProcessWork { get; } = new(name: "sdf.collapse", kinds: [Runs, Kept, Stopped, Passes, DroppedPasses, Priced, Quiet, Tried, Taken, RefusedShape, RefusedFold, RefusedFacing, RefusedLinks, RefusedSamples, RefusedLines, RefusedStrays, Listed, Measured, Copies]);

    /// <summary>Returns a mesh with its coarser levels of detail.</summary>
    /// <param name="mesh">The merged mesh.</param>
    /// <param name="preserveFeatures">Limits crease and material-edge error to the largest bake-cell dimension divided
    /// by 8, while face interiors use the ordinary level budget. A mesh without detectable features retains its base surface.</param>
    /// <returns>The mesh with <see cref="SdfMesh.Levels"/> set, its vertices followed by those its levels made (its own
    /// triangles and indices unchanged); <paramref name="mesh"/> itself when it carries no vertex normals, no contour cell,
    /// members (whose draws no host box bounds, so none chooses a level), or no level saves enough
    /// (<see cref="KeptShare"/>).</returns>
    /// <param name="owner">The workspace owner charged for the collapse's tables, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    /// <param name="allocator">The native allocator the collapse's lists come from, so a background bake's scratch never reaches the collector, or <see langword="null"/> to rent them.</param>
    public static SdfMesh Levels(SdfMesh mesh, bool preserveFeatures = false, IAllocationObserver? owner = null, IAllocator? allocator = null) {
        using var levelling = BeginLevels(allocator: allocator, mesh: mesh, owner: owner, preserveFeatures: preserveFeatures);

        while (!levelling.Advance(budget: WorkBudget.Unbounded)) { }

        return levelling.Take();
    }
    /// <summary>Begins <see cref="Levels"/> as resumable work, which reads nothing until its first step: each
    /// <see cref="Levelling.Advance"/> runs it on from where the last stopped, and once one answers <see langword="true"/>,
    /// <see cref="Levelling.Take"/> returns <see cref="Levels"/>' mesh bit for bit, whatever budgets cut it, and
    /// <see cref="ProcessWork"/> holds what one call of it counts.</summary>
    /// <param name="mesh">The merged mesh.</param>
    /// <param name="preserveFeatures">Whether coarser levels limit crease and material-edge error (<see cref="Levels"/>).</param>
    /// <param name="owner">The workspace owner charged for the collapse's tables, or <see langword="null"/> for none.</param>
    /// <param name="allocator">The native allocator the collapse's lists come from, or <see langword="null"/> to rent
    /// them.</param>
    /// <returns>The levelling, which its caller disposes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static Levelling BeginLevels(SdfMesh mesh, bool preserveFeatures = false, IAllocationObserver? owner = null, IAllocator? allocator = null) {
        ArgumentNullException.ThrowIfNull(argument: mesh);

        return new Levelling(allocator: allocator, mesh: mesh, owner: owner, preserveFeatures: preserveFeatures);
    }

    /// <summary>
    /// A mesh's levelling (<see cref="Levels"/>) run in steps (<see cref="IResumableWork"/>). Its cursor, its tables
    /// (native, in its own workspace), its collapser and its partial levels are its own between steps, which never overlap
    /// and may run on different threads; it holds the planes it reads from the step that first reads them to its last. It
    /// resumes between its phases and inside each loop over the mesh's vertices, corners, triangles, samples, places, a
    /// pass's candidates and woken places, and the feature walk's heap; a pass's candidate order is sorted in steps (a
    /// total order, so the order a step leaves is the whole sort's). An exception a step throws is the one
    /// <see cref="Levels"/> throws, and the levelling is then only disposed.
    /// </summary>
    public sealed class Levelling : IResumableWork, IDisposable {
        // The levelling's phases, in order: the checks and the workspace; the clusters' centroids, splits and numbering;
        // the triangles reordered cluster by cluster and the positions and normals copied; the collapser's setup; each
        // cluster's triangles counted; each level's run, the seams released before the first level drawn whole; and the
        // levelled mesh's positions, normals and made vertices copied.
        private enum Phase : byte { Start, Centroids, Splits, Clustered, Reordered, ReorderedPositions, ReorderedNormals, Setup, Counted, Released, Run, Positions, Normals, Made, Ended }

        private readonly SdfMesh m_input;
        private readonly bool m_preserveFeatures;
        private readonly IAllocationObserver? m_owner;
        private readonly IAllocator? m_allocator;
        private Phase m_phase;
        private int m_cursor;
        private bool m_stepping;
        private bool m_disposed;
        private RentedScope? m_scope;
        // The meshes whose needs the levelling holds across its steps (SdfMesh.Held lives one call): the input while its
        // triangles are clustered and reordered, and the mesh levelled from the collapser's setup to the levelled mesh's
        // copy; and the planes of the one read now, the input's and then the levelled mesh's.
        private SdfMesh? m_heldInput;
        private SdfMesh? m_heldMesh;
        private ReadOnlyMemory<Vector3> m_positions;
        private ReadOnlyMemory<Vector3> m_normals;
        private ReadOnlyMemory<uint> m_indices;
        private ReadOnlyMemory<uint> m_materials;
        // The mesh levelled (the input, or its triangles reordered cluster by cluster), the levels it may make, and each
        // one's distance budget and least normal cosine.
        private SdfMesh m_mesh;
        private int m_levelCount;
        private double[] m_errors = [];
        private double[] m_cosines = [];
        // The clusters' partition: each triangle's centroid, the triangles cluster by cluster, a split's keys, places and
        // halves, each cluster's start in the order, the clusters and the one a numbered triangle is in, and each reordered
        // triangle's cluster.
        private OwnedBuffer<Vector3> m_centroids = null!;
        private OwnedBuffer<int> m_order = null!;
        private OwnedBuffer<float> m_keys = null!;
        private OwnedBuffer<int> m_places = null!;
        private OwnedBuffer<int> m_split = null!;
        private OwnedBuffer<int> m_starts = null!;
        private SdfMesh.Construction? m_check;
        private SdfLatticeSteps? m_splitting;
        private int m_clusterCount;
        private int m_cluster;
        private OwnedBuffer<int>? m_clusterOf;
        // The reordered mesh's planes.
        private Memory<uint> m_reordered;
        private Memory<uint> m_reorderedMaterials;
        private Memory<Vector3> m_reorderedPositions;
        private Memory<Vector3> m_reorderedNormals;
        // The collapse: its collapser, the levels it kept, each clustered level's cluster runs, the triangles of the level
        // before, the level under way and the passes run before it.
        private Collapser? m_collapser;
        private List<SdfMeshLevel> m_levels = [];
        private List<int> m_runs = [];
        private int m_kept;
        private int m_level;
        private int m_passed;
        // The levelled mesh: its clusters, its positions and normals with the made vertices past its own, and the mesh.
        private SdfMeshClusters? m_clusters;
        private Memory<Vector3> m_levelledPositions;
        private Memory<Vector3> m_levelledNormals;
        private SdfMesh? m_levelled;

        internal Levelling(SdfMesh mesh, bool preserveFeatures, IAllocationObserver? owner, IAllocator? allocator) {
            m_input = mesh;
            m_mesh = mesh;
            m_preserveFeatures = preserveFeatures;
            m_owner = owner;
            m_allocator = allocator;
        }

        /// <inheritdoc/>
        /// <exception cref="ObjectDisposedException">The levelling was disposed before it ended.</exception>
        /// <exception cref="InvalidOperationException">An earlier step threw.</exception>
        public bool Advance(WorkBudget budget) {
            if (m_levelled is not null) { return true; }
            ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
            if (m_stepping) { throw new InvalidOperationException(message: "A step of the levelling threw, so it can only be disposed."); }
            // Stands while the step runs, and so after a step that throws.
            m_stepping = true;
            while (m_phase != Phase.Ended) {
                if (!Step(budget: budget)) { break; }
                if ((m_phase != Phase.Ended) && budget.Spent) { break; }
            }
            m_stepping = false;

            return (m_phase == Phase.Ended);
        }
        /// <summary>Returns the levelled mesh, once <see cref="Advance"/> has answered <see langword="true"/>: what
        /// <see cref="Levels"/> returns, which disposing the levelling leaves as it is.</summary>
        /// <returns>The levelled mesh.</returns>
        /// <exception cref="InvalidOperationException">The levelling has not ended.</exception>
        public SdfMesh Take() => (m_levelled ?? throw new InvalidOperationException(message: "The levelling has not ended."));
        /// <summary>Releases the levelling's workspace, its collapser and its holds on the planes; the levelled mesh, once
        /// taken, lives on.</summary>
        public void Dispose() {
            m_disposed = true;
            Release();
        }

        // Runs the phase under way until it ends and the next is entered (true), or stops at one of its resume points.
        private bool Step(WorkBudget budget) => m_phase switch {
            Phase.Start => Start(),
            Phase.Centroids => Centroids(budget: budget),
            Phase.Splits => Splits(budget: budget),
            Phase.Clustered => Clustered(budget: budget),
            Phase.Reordered => Reordered(budget: budget),
            Phase.ReorderedPositions => ReorderedPositions(budget: budget),
            Phase.ReorderedNormals => ReorderedNormals(budget: budget),
            Phase.Setup => Setup(budget: budget),
            Phase.Counted => (m_collapser!.CountClusters(budget: budget) && NextLevel()),
            Phase.Released => (m_collapser!.ReleaseSeams(budget: budget) && BeginRun()),
            Phase.Run => Run(budget: budget),
            Phase.Positions => Positions(budget: budget),
            Phase.Normals => Normals(budget: budget),
            Phase.Made => Made(budget: budget),
            _ => true,
        };
        // Enters a phase at the start of its loop.
        private bool Enter(Phase phase) {
            m_phase = phase;
            m_cursor = 0;

            return true;
        }
        // Ends the levelling with its mesh, releasing its workspace.
        private bool End(SdfMesh levelled) {
            m_levelled = levelled;
            Release();

            return Enter(phase: Phase.Ended);
        }
        private void Release() {
            m_splitting?.Dispose();
            if (m_collapser is { } collapser) {
                m_collapser = null;
                collapser.Release();
            }
            if (m_heldInput is { } input) {
                m_heldInput = null;
                input.Unneed();
            }
            if (m_heldMesh is { } mesh) {
                m_heldMesh = null;
                mesh.Unneed();
            }
            m_scope?.Dispose();
            m_scope = null;
        }

        private bool Start() {
            var mesh = m_input;
            var cell = VectorFunctions.MaxComponent(value: mesh.BakeCell);

            if (!mesh.HasNormals || !mesh.Members.IsEmpty || !(cell > 0f) || (mesh.TriangleCount < 4)) { return End(levelled: mesh); }

            // A mesh whose features are preserved (lettering) makes only the levels a view resolving its tier takes: its
            // strokes are what it shows, which the coarser levels' wider normal bounds would let merge.
            m_levelCount = (m_preserveFeatures ? ResolvedLevels : CellShares.Length);
            m_errors = new double[m_levelCount];
            m_cosines = new double[m_levelCount];
            for (var level = 0; (level < m_levelCount); level++) {
                m_errors[level] = (CellShares[level] * cell);
                m_cosines[level] = Math.Cos(d: ((NormalDegrees[level] * Math.PI) / 180.0));
            }
            m_scope = new RentedScope(allocator: m_allocator, owner: m_owner);

            // A mesh large enough to stand partly near and partly far is drawn in clusters: its own triangles reordered
            // cluster by cluster, which every clustered level keeps (Collapser.Run lists alive triangles in their order).
            // Its triangles are split at the median of their centroids along the longest extent of the largest cluster,
            // again and again, while that cluster holds at least twice ClusterTriangles and is longer than ClusterSide; a
            // mesh shorter than ClusterExtent or too small to split is levelled whole, as is one whose features are kept.
            if (m_preserveFeatures || (VectorFunctions.MaxComponent(value: (mesh.PositionHigh - mesh.PositionLow)) < ClusterExtent) || (mesh.TriangleCount < (2 * ClusterTriangles))) { return Collapse(); }

            // The partition reads the input's planes under a need held past this step, until Release.
            var held = mesh.Hold();
            var triangles = mesh.TriangleCount;

            m_heldInput = mesh;
            (m_positions, m_normals, m_indices, m_materials) = (held.Positions, held.Normals, held.Indices, held.TriangleMaterials);
            m_centroids = m_scope.Buffer<Vector3>(length: triangles);
            m_order = m_scope.Buffer<int>(length: triangles);
            m_keys = m_scope.Buffer<float>(length: triangles);
            m_places = m_scope.Buffer<int>(length: triangles);
            m_split = m_scope.Buffer<int>(length: triangles);

            return Enter(phase: Phase.Centroids);
        }
        private bool Centroids(WorkBudget budget) {
            var positions = m_positions.Span;
            var indices = m_indices.Span;
            var triangles = m_input.TriangleCount;
            var done = 0;

            while (m_cursor < triangles) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var triangle = m_cursor++;

                m_centroids[triangle] = (((positions[((int)indices[(3 * triangle)])] + positions[((int)indices[((3 * triangle) + 1)])]) + positions[((int)indices[((3 * triangle) + 2)])]) / 3f);
                m_order[triangle] = triangle;
            }
            // Each cluster a run of the order between consecutive starts, split in place.
            m_starts = m_scope!.Buffer<int>(length: (SdfMeshClusters.MostClusters + 1));
            m_starts[0] = 0;
            m_starts[1] = triangles;
            m_clusterCount = 1;

            return Enter(phase: Phase.Splits);
        }
        // One split a step of the loop: each is whole, since its sort orders keys that may tie (two centroids at one
        // coordinate), whose order a sort cut into steps could change.
        private bool Splits(WorkBudget budget) {
            while (m_clusterCount < SdfMeshClusters.MostClusters) {
                var previous = m_clusterCount;
                m_splitting ??= new SdfLatticeSteps(SplitLargest());
                if (!m_splitting.Advance(budget)) { return false; }
                m_splitting = null;
                if (previous == m_clusterCount) { break; }
                if (budget.Spent) { return false; }
            }
            if (m_clusterCount < 2) { return Collapse(); }
            m_clusterOf = m_scope!.Buffer<int>(length: m_input.TriangleCount);
            m_cluster = 0;
            return Enter(phase: Phase.Clustered);
        }

        private IEnumerable<bool> SplitLargest() {
            var count = m_clusterCount;
            var largest = -1;
            var axis = 0;

            for (var cluster = 0; (cluster < count); cluster++) {
                var holds = (m_starts[(cluster + 1)] - m_starts[cluster]);

                if ((holds < (2 * ClusterTriangles)) || ((largest >= 0) && (holds <= (m_starts[(largest + 1)] - m_starts[largest])))) { continue; }
                var low = new Vector3(value: float.PositiveInfinity);
                var high = new Vector3(value: float.NegativeInfinity);

                for (var at = m_starts[cluster]; (at < m_starts[(cluster + 1)]); at++) {
                    if ((at & 1023) == 1023) { yield return false; }
                    low = Vector3.Min(value1: low, value2: m_centroids[m_order[at]]);
                    high = Vector3.Max(value1: high, value2: m_centroids[m_order[at]]);
                }
                var size = (high - low);
                var longest = VectorFunctions.MaxComponent(value: size);

                if (longest < ClusterSide) { continue; }
                largest = cluster;
                axis = ((size.X == longest) ? 0 : ((size.Y == longest) ? 1 : 2));
            }
            if (largest < 0) { yield break; }

            var start = m_starts[largest];
            var length = (m_starts[(largest + 1)] - start);
            for (var at = 0; at < length; at++) {
                if ((at & 1023) == 1023) { yield return false; }
                m_keys[at] = m_centroids[m_order[start + at]][axis];
                m_places[at] = at;
            }
            var middle = length / 2;
            foreach (var _ in Partition(length, middle)) { yield return false; }

            // Each half keeps its input order. Scatter its membership and traverse the original once to restore
            // that order, avoiding the two secondary sorts of the original ordinals.
            for (var at = 0; at < length; at++) {
                if ((at & 1023) == 1023) { yield return false; }
                m_split[m_places[at]] = at;
            }
            var lower = 0;
            var upper = middle;
            for (var at = 0; at < length; at++) {
                if ((at & 1023) == 1023) { yield return false; }
                m_places[m_split[at] < middle ? lower++ : upper++] = m_order[start + at];
            }
            for (var at = 0; at < length; at += 4096) {
                var run = Math.Min(4096, length - at);
                m_places.AsSpan(at, run).CopyTo(m_order.AsSpan(start + at, run));
                yield return false;
            }
            for (var after = count + 1; after > largest + 1; after--) { m_starts[after] = m_starts[after - 1]; }
            m_starts[largest + 1] = start + middle;
            m_clusterCount = count + 1;
        }

        // Only the partition straddling the median can change cluster membership. Preserve the median-of-three
        // pivots and equal-key swaps of the paired span sort, including its fallback for an unbalanced tree.
        private IEnumerable<bool> Partition(int length, int middle) {
            var left = 0;
            var right = length - 1;
            var depth = 2 * (1 + BitOperations.Log2((uint)length));
            var work = 0;
            while (left < middle && right >= middle) {
                var size = right - left + 1;
                if (size <= 16) {
                    m_keys.AsSpan(left, size).Sort(m_places.AsSpan(left, size));
                    yield break;
                }
                if (depth-- == 0) {
                    for (var i = size / 2; i >= 1; i--) {
                        Down(i, size);
                        if ((++work & 127) == 0) { yield return false; }
                    }
                    for (var i = size; i > 1; i--) {
                        Swap(left, left + i - 1);
                        Down(1, i - 1);
                        if ((++work & 127) == 0) { yield return false; }
                    }
                    yield break;
                }
                var center = left + ((right - left) / 2);
                if (m_keys[left] > m_keys[center]) { Swap(left, center); }
                if (m_keys[left] > m_keys[right]) { Swap(left, right); }
                if (m_keys[center] > m_keys[right]) { Swap(center, right); }
                var pivot = m_keys[center];
                Swap(center, right - 1);
                var lo = left;
                var hi = right - 1;
                while (lo < hi) {
                    while (m_keys[++lo] < pivot) { if ((++work & 1023) == 0) { yield return false; } }
                    while (m_keys[--hi] > pivot) { if ((++work & 1023) == 0) { yield return false; } }
                    if (lo >= hi) { break; }
                    Swap(lo, hi);
                    if ((++work & 1023) == 0) { yield return false; }
                }
                Swap(lo, right - 1);
                if (lo < middle) { left = lo + 1; }
                else { right = lo - 1; }
            }

            void Swap(int a, int b) {
                (m_keys[a], m_keys[b]) = (m_keys[b], m_keys[a]);
                (m_places[a], m_places[b]) = (m_places[b], m_places[a]);
            }

            void Down(int i, int size) {
                while (i <= size / 2) {
                    var child = 2 * i;
                    if (child < size && m_keys[left + child - 1] < m_keys[left + child]) { child++; }
                    if (m_keys[left + i - 1] >= m_keys[left + child - 1]) { break; }
                    Swap(left + i - 1, left + child - 1);
                    i = child;
                }
            }
        }

        private bool Clustered(WorkBudget budget) {
            var clusterOf = m_clusterOf!;
            var triangles = m_input.TriangleCount;
            var done = 0;

            while (m_cursor < triangles) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var at = m_cursor++;

                while (at >= m_starts[(m_cluster + 1)]) { m_cluster++; }
                clusterOf[at] = m_cluster;
            }
            m_reordered = RentedScope.Allocate<uint>(m_input.Products, m_indices.Length);
            m_reorderedMaterials = RentedScope.Allocate<uint>(m_input.Products, m_materials.Length);

            return Enter(phase: Phase.Reordered);
        }
        // The mesh with its own triangles (indices and triangle materials) in the clusters' order, every other plane as it
        // was: the triangles reordered, then the positions and normals copied.
        private bool Reordered(WorkBudget budget) {
            var order = m_order.GetSpan();
            var indices = m_indices.Span;
            var materials = m_materials.Span;
            var reordered = m_reordered.Span;
            var reorderedMaterials = m_reorderedMaterials.Span;
            var done = 0;

            while (m_cursor < order.Length) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var at = m_cursor++;
                var triangle = order[at];

                indices.Slice(start: (3 * triangle), length: 3).CopyTo(destination: reordered[(3 * at)..]);
                if (!materials.IsEmpty) { reorderedMaterials[at] = materials[triangle]; }
            }
            m_reorderedPositions = RentedScope.Allocate<Vector3>(m_input.Products, m_positions.Length);

            return Enter(phase: Phase.ReorderedPositions);
        }
        private bool ReorderedPositions(WorkBudget budget) {
            if (!SdfMeshSteps.Copy(budget: budget, copied: ref m_cursor, destination: m_reorderedPositions.Span, source: m_positions.Span)) { return false; }
            m_reorderedNormals = RentedScope.Allocate<Vector3>(m_input.Products, m_normals.Length);

            return Enter(phase: Phase.ReorderedNormals);
        }
        private bool ReorderedNormals(WorkBudget budget) {
            if (!SdfMeshSteps.Copy(budget: budget, copied: ref m_cursor, destination: m_reorderedNormals.Span, source: m_normals.Span)) { return false; }
            m_check ??= new SdfMesh.Construction(positions: m_reorderedPositions, indices: m_reordered, normals: m_reorderedNormals, triangleMaterials: m_reorderedMaterials);
            if (!m_check.Advance(budget)) { return false; }
            var validated = m_check;
            m_check = null;
            m_mesh = new SdfMesh(validated) {
                Products = m_input.Products,
                BakeCell = m_input.BakeCell,
                BakedSites = m_input.BakedSites,
                Encloses = m_input.Encloses,
            };

            return Collapse();
        }
        // Starts the collapser on the mesh levelled, whose planes it and the levelled mesh's copy read under a need held
        // past this step, until Release.
        private bool Collapse() {
            var held = m_mesh.Hold();

            m_heldMesh = m_mesh;
            (m_positions, m_normals, m_indices, m_materials) = (held.Positions, held.Normals, held.Indices, held.TriangleMaterials);
            m_collapser = new Collapser(clusterOf: m_clusterOf, cosines: m_cosines, errors: m_errors, held: in held, preserveFeatures: m_preserveFeatures, scope: m_scope!);

            return Enter(phase: Phase.Setup);
        }
        private bool Setup(WorkBudget budget) {
            var collapser = m_collapser!;

            if (!collapser.Setup(budget: budget)) { return false; }
            if (m_preserveFeatures && !collapser.HasFeatures) { return End(levelled: m_mesh); }
            m_levels = new List<SdfMeshLevel>(capacity: CellShares.Length);
            m_kept = m_mesh.TriangleCount;
            m_runs = [];
            m_level = -1;
            if (m_clusterOf is null) { return NextLevel(); }
            collapser.BeginCount(into: m_runs);

            return Enter(phase: Phase.Counted);
        }
        // Starts the next level's run, past the clustered runs releasing the seams first; past the last level, ends them.
        private bool NextLevel() {
            m_level++;
            if (m_level >= m_levelCount) { return Ending(); }
            // Past the clustered runs the seams the clusters share move too: those levels are drawn whole.
            if ((m_clusterOf is not null) && (m_level == ClusteredRuns)) {
                m_collapser!.BeginRelease();

                return Enter(phase: Phase.Released);
            }

            return BeginRun();
        }
        private bool BeginRun() {
            var collapser = m_collapser!;

            m_passed = collapser.PassesRun;
            collapser.BeginRun(kept: m_kept, level: m_level);

            return Enter(phase: Phase.Run);
        }
        private bool Run(WorkBudget budget) {
            var collapser = m_collapser!;

            if (!collapser.Run(budget: budget)) { return false; }

            var made = collapser.Made;

            ProcessWork.Count(kind: Runs);
            if (made is null) {
                ProcessWork.Add(amount: (collapser.PassesRun - m_passed), kind: DroppedPasses);

                return NextLevel();
            }
            ProcessWork.Count(kind: Kept);
            // A sample later tracked to a nearer triangle can measure a coarser level nearer than a finer one; each bound
            // holds, and the larger holds for both.
            m_levels.Add(item: ((m_levels.Count == 0) ? made : (made with { Error = MathF.Max(x: made.Error, y: m_levels[^1].Error) })));
            m_kept = made.TriangleCount;
            if ((m_clusterOf is null) || (m_level >= ClusteredRuns)) { return NextLevel(); }
            collapser.BeginCount(into: m_runs);

            return Enter(phase: Phase.Counted);
        }
        // Ends the levels: the mesh itself when none is kept, the mesh with its levels when they made no vertex, else the
        // levelled mesh's planes.
        private bool Ending() {
            var collapser = m_collapser!;

            collapser.CountSamples();
            if (m_levels.Count == 0) { return End(levelled: m_mesh); }
            m_clusters = ((m_clusterOf is null) ? null : collapser.Clusters(clusters: m_clusterCount, runs: m_runs));
            if (collapser.MadeVertices == 0) { return End(levelled: (m_mesh with { Clusters = m_clusters, Levels = m_levels })); }
            // Every made vertex is kept, whichever levels name it, past the mesh's own vertices, which alone its own
            // triangles name.
            m_levelledPositions = RentedScope.Allocate<Vector3>(m_mesh.Products, m_mesh.VertexCount + collapser.MadeVertices);
            m_levelledNormals = RentedScope.Allocate<Vector3>(m_mesh.Products, m_levelledPositions.Length);

            return Enter(phase: Phase.Positions);
        }
        private bool Positions(WorkBudget budget) =>
            (SdfMeshSteps.Copy(budget: budget, copied: ref m_cursor, destination: m_levelledPositions.Span, source: m_positions.Span) && Enter(phase: Phase.Normals));
        private bool Normals(WorkBudget budget) =>
            (SdfMeshSteps.Copy(budget: budget, copied: ref m_cursor, destination: m_levelledNormals.Span, source: m_normals.Span) && Enter(phase: Phase.Made));
        private bool Made(WorkBudget budget) {
            var vertices = m_mesh.VertexCount;

            if (!m_collapser!.WriteMade(budget: budget, normals: m_levelledNormals.Span[vertices..], positions: m_levelledPositions.Span[vertices..], written: ref m_cursor)) { return false; }

            m_check ??= new SdfMesh.Construction(positions: m_levelledPositions, indices: Carried(mesh: m_mesh, plane: m_indices), normals: m_levelledNormals, triangleMaterials: Carried(mesh: m_mesh, plane: m_materials));
            if (!m_check.Advance(budget)) { return false; }
            var validated = m_check;
            m_check = null;
            return End(levelled: new SdfMesh(validated) {
                Products = m_mesh.Products,
                BakeCell = m_mesh.BakeCell,
                Clusters = m_clusters,
                Encloses = m_mesh.Encloses,
                Levels = m_levels,
            });
        }
    }

    // A plane of the mesh the levelled mesh carries unchanged: the mesh's own array, shared, when nothing lets it go (an
    // array the collector owns, of a mesh that never restores its planes); else a copy that outlives the hold.
    private static ReadOnlyMemory<uint> Carried(SdfMesh mesh, ReadOnlyMemory<uint> plane) =>
        ((mesh.Products is not null || (!mesh.LetsGoPlanes && !RentedScope.RequiresOwner(plane))) ? plane : plane.ToArray());

    /// <summary>The collapse runs whose levels a clustered mesh draws cluster by cluster, from the finest (a quarter and
    /// half a cell, <see cref="CellShares"/>): the levels a draw near enough to hold some of its triangles near and some
    /// far takes. Their seams stay where they are, which costs those levels the seam's vertices (a few percent of a tree's
    /// at eight clusters; a third run, at one cell, cost the forest more than its clusters saved); past them a mesh is
    /// collapsed and drawn whole.</summary>
    public const int ClusteredRuns = 2;
    /// <summary>The longest extent, in object units, past which a mesh is drawn in clusters: a mesh shorter than it
    /// spans too little depth from any eye far enough to need no level finer than another part of it.</summary>
    public const float ClusterExtent = 4f;
    /// <summary>The fewest triangles of its own a cluster holds: a mesh is split while its largest cluster holds twice
    /// this many and is longer than <see cref="ClusterSide"/>, up to <see cref="SdfMeshClusters.MostClusters"/>, which
    /// gives a forest tree of about 300,000 triangles eight.</summary>
    public const int ClusterTriangles = 32768;
    /// <summary>The shortest a cluster's longest extent is split at, in object units.</summary>
    public const float ClusterSide = 1.5f;

    // One mesh's collapses. A place is a position some vertices share (a crease's copies, one per face about it); a
    // collapse moves every vertex at one place onto a neighbouring place's vertices, keeping each triangle's own side of a
    // crease. Each vertex and material its triangles carry is a sample, tracked to the triangle it is measured to.
    // Collapses run in passes: each pass lists every place's triangles, and a place a collapse moved triangles onto takes
    // part in no other collapse that pass, since its list misses them.
    private sealed class Collapser {
        private const byte Free = 0;
        private const byte Locked = 2;
        private const byte Slides = 1;
        // The slide targets Kind keeps per place; a place with more recomputes them.
        private const int SlideTargets = 4;

        private readonly OwnedBuffer<int> m_placeOf;
        // Each place's position, in doubles.
        private OwnedBuffer<Point> m_point = null!;
        // The mesh's own vertices' normals; past them, each vertex a collapse made, at its place with its normal; past
        // those, the vertices the collapse being measured would make (Normal reads all three).
        private OwnedBuffer<Vector3> m_normals = null!;
        private readonly int m_ownVertices;
        private readonly List<(int Place, Vector3 Normal)> m_madeVertices = [];
        private List<Vector3> m_making = null!;
        // Each own vertex's distance along the mesh to the nearest sharp turn of its surface (FeatureDistances).
        private OwnedBuffer<double> m_feature = null!;
        private readonly bool m_waivesNormals;
        // The collapse being measured: the copies on each side of its edge at the place and the neighbour, and the place's
        // other copies with the neighbour's vertices they take (Map).
        private int m_fromFirst;
        private int m_toFirst;
        private int m_fromSecond;
        private int m_toSecond;
        private List<(int From, int To)> m_otherCopies = null!;
        private readonly OwnedBuffer<int> m_corners;
        // Each corner's place, m_placeOf of its vertex, which Commit keeps beside m_corners.
        private readonly OwnedBuffer<int> m_cornerPlace;
        private readonly OwnedBuffer<uint> m_materials;
        private readonly OwnedBuffer<bool> m_alive;
        private OwnedBuffer<double> m_quadrics = null!;
        private int m_places;
        private readonly int m_triangles;
        private readonly bool m_carriesMaterials;

        private int m_aliveTriangles;

        // The samples: each one's vertex, material, distance and normal cosine at the triangle it is tracked to, and the
        // next sample tracked to the same triangle.
        private OwnedBuffer<int> m_sampleVertex = null!;
        private int m_sampleCount;
        private OwnedBuffer<uint> m_sampleMaterial = null!;
        private OwnedBuffer<double> m_sampleDistance = null!;
        private OwnedBuffer<int> m_sampleNext = null!;
        private OwnedBuffer<int> m_tracked = null!;

        // The line samples: each crease or material edge vertex and each such edge's midpoint, tracked to the edge of the
        // line it lies nearest now, keyed by the edge's places; and each one's distance there. A surface sample can sit
        // inside a triangle that fills a notch in a face's outline at no distance, so the line itself is measured.
        private OwnedBuffer<double> m_lineX = null!;
        private OwnedBuffer<double> m_lineY = null!;
        private OwnedBuffer<double> m_lineZ = null!;
        private OwnedBuffer<double> m_lineDistance = null!;
        private OwnedBuffer<int> m_lineNext = null!;
        private readonly OwnedLongMap<(int First, int Last)> m_lines;

        // Each triangle's bound on how far it strays from the mesh's own surface (zero for the mesh's own triangles).
        private OwnedBuffer<double> m_stray = null!;
        // A pass's triangles about each place; the pass a collapse moved triangles onto a place (touched) or changed the
        // triangles about it (changed); what each place may do.
        private OwnedBuffer<int> m_fanStart = null!;
        private OwnedBuffer<int> m_fan = null!;
        private OwnedBuffer<int> m_filled = null!;
        private OwnedBuffer<int> m_touched = null!;
        private OwnedBuffer<int> m_changed = null!;
        // Rejected directed edges stay rejected until the fan the refusal read changes: the collapsing place's always, the
        // neighbour's for a link refusal, and the level's budget for a measured one. Commit stamps every old fan endpoint.
        // No cached result ever accepts a collapse.
        private OwnedBuffer<int> m_revisions = null!;

        // Keyed by the directed edge (from, to) and holding the two revisions it was refused at, each packed high then low.
        private OwnedLongMap<long> m_rejected = null!;
        // The refusals that read the neighbour's vertices (a corner's third face matched to one, CopyAt), keyed and packed
        // as m_rejected's links are: each stands while both fans stand, and only through the level that made it, since
        // the copy a face takes follows the level's normal bound. Run clears it as each level starts.
        private OwnedLongMap<long> m_copiedRejected = null!;
        // The refusals a few triangles of the place's fan decided (TriangleKeep), keyed by the directed edge: a fold reads
        // one triangle, a facing test that triangle and the collapsed edge's two. Each stands, at every level its word
        // allows, while every triangle it read keeps its stamp: Commit, the one writer of corners and of liveness,
        // restamps every triangle whose corners it moves or removes, and a restamped triangle's places are all restamped
        // too, which wakes the refused place.
        private OwnedLongMap<TriangleKeep> m_triangleRejected = null!;
        private OwnedBuffer<int> m_triangleStamps = null!;
        // The try under way's refusal when its triangles alone decided it (RefusedBy ByFold or ByFacing): the triangle
        // that refused, the collapsed edge's two triangles a facing refusal also read (-1 for a fold), and whether the
        // refusal may be kept by their stamps (m_triangleRejected) rather than by the place's revision.
        private int m_refusedTriangle;
        private int m_refusedFirst;
        private int m_refusedSecond;
        private bool m_keptByTriangles;

        private int m_revision;
        private int m_budget;
        // Each level's distance budget and least normal cosine, finest first: both loosen level by level, so a sample
        // the level's bounds refuse names the first level whose bounds could hold it (NeededLevel). The budget that
        // the latest measured refusal stands through (Pass records it).
        private readonly double[] m_errors;
        private readonly double[] m_cosines;
        private int m_refusedThrough;

        // Midpoint searches are shared only while PrepareFrom's source fan is unchanged. A search may stop once its
        // witness cannot raise the current triangle's bound; Next resumes it when another target needs a tighter bound.
        private Dictionary<(long Edge, uint Material), (double Distance, int Next)> m_reverseEdges = null!;

        private OwnedBuffer<byte> m_kind = null!;
        private OwnedBuffer<int> m_slideTargets = null!;
        private OwnedBuffer<int> m_slideCounts = null!;
        private readonly double m_lineLimit;
        // A pass's candidates, keyed by cost and place, and their sort's scratch and cursor (Listed, Ordered).
        private OwnedBuffer<(double Cost, int Place)> m_candidateKeys = null!;
        private OwnedBuffer<(double Cost, int Place)> m_candidateScratch = null!;
        private SdfMeshSteppedSort<(double Cost, int Place), ItemThenIndexOrder<double>> m_candidateSort;

        // The quiet places (TryPlace): each one's revision and the budget its refusals stand through when it went quiet,
        // the cost a pass listed it at and the pass that left it out of its candidates; the woken places of this pass
        // still to take (Wake), cheapest first; and the candidate the pass is taking, whose key orders a woken place.
        private OwnedBuffer<bool> m_quiet = null!;
        private OwnedBuffer<int> m_quietRevision = null!;
        private OwnedBuffer<int> m_quietThrough = null!;
        private OwnedBuffer<double> m_quietCost = null!;
        private OwnedBuffer<int> m_leftOut = null!;
        private OwnedBuffer<(double Cost, int Place)> m_woken = null!;
        private int m_wokenCount;
        private (double Cost, int Place) m_taking;

        private int m_pass;

        // The collapser's work runs in steps (IResumableWork through SdfMeshCollapse.Levelling): its setup (Setup), each
        // cluster count (CountClusters), the seams' release (ReleaseSeams), each level's run (Run) and the made vertices'
        // copy (WriteMade), one at a time, each keeping its phase and its loop's cursor here; Fans keeps its own, since the
        // setup, the release and a run each list the fans as one of their phases.
        private SetupPhase m_setup;
        private RunPhase m_run;
        private int m_cursor;
        private int m_fansStep;
        private int m_fansAt;
        // The planes the setup reads, under the hold its caller keeps to the setup's end, and the mesh's sites.
        private readonly ReadOnlyMemory<Vector3> m_heldPositions;
        private readonly ReadOnlyMemory<Vector3> m_heldNormals;
        private readonly ReadOnlyMemory<uint> m_heldIndices;
        private readonly ReadOnlyMemory<uint> m_heldMaterials;
        private readonly ReadOnlyMemory<int> m_sites;
        private SdfMeshWeld? m_siteWeld;
        private readonly RentedScope m_scope;
        // The setup's tables: the first cluster to hold each place; each vertex's first material and whether it has one,
        // the second materials sampled, and each sample's triangle and vertex.
        private OwnedBuffer<int> m_seamFirst = null!;
        private OwnedBuffer<uint> m_firstMaterial = null!;
        private OwnedBuffer<bool> m_hasMaterial = null!;
        private HashSet<(int Vertex, uint Material)>? m_sampleOf;
        private OwnedBuffer<int> m_sampleTriangles = null!;
        private OwnedBuffer<int> m_sampleVertices = null!;
        // FeatureDistances' tables and walk: its reach and sharpness, each place's nearest turn and its label, the
        // union-find of its turn lines, each place's two sharp neighbours and how many it has, whether its copies part
        // sharply and whether it is a corner, and the walk's heap.
        private double m_reach;
        private double m_sharp;
        private OwnedBuffer<double> m_d1 = null!;
        private OwnedBuffer<int> m_label1 = null!;
        private OwnedBuffer<int> m_parent = null!;
        private OwnedBuffer<int> m_n0 = null!;
        private OwnedBuffer<int> m_n1 = null!;
        private OwnedBuffer<int> m_sharpDegree = null!;
        private OwnedBuffer<bool> m_splitSharp = null!;
        private OwnedBuffer<bool> m_isCorner = null!;
        private OwnedBuffer<(double Distance, int Place, int Label)> m_heap = null!;
        private int m_heapCount;
        // A cluster count's runs and where this count's start (BeginCount).
        private List<int>? m_countInto;
        private int m_countStart;
        // The level run under way (BeginRun): its distance budget, least normal cosine and kept target, its pass, the
        // alive triangles before that pass and the triangles the pass before removed; the pass's candidates listed, quiet
        // places left out, collapses tried and taken; the level's planes and the largest distance measured; and the level
        // made, or null for none.
        private double m_runError;
        private double m_runCosine;
        private double m_runTarget;
        private int m_runPass;
        private int m_runBefore;
        private int m_runRemoved;
        private int m_listed;
        private long m_leftQuiet;
        private long m_passTried;
        private int m_passTaken;
        private Memory<uint> m_levelIndices;
        private Memory<uint> m_levelMaterials;
        private int m_levelAt;
        private double m_largest;

        // The setup's phases, in order: each vertex's place, each place's point, the own normals copied, each corner's
        // vertex and place, each triangle's material and liveness, the clusters counted and the seams their triangles
        // share, the samples listed and tracked, the fans, each place's kind and lines, each triangle's plane, and the
        // distances to sharp turns (FeatureDistances: each place's turns, the turn lines joined, the walk seeded at the
        // turns and along sharp edges, and walked).
        private enum SetupPhase : byte { Places, Points, Normals, Corners, Triangles, Clusters, Seams, Initialize, Samples, Tracked, Fans, Kinds, Faces, Features, Turns, Joined, Seeded, Edges, Walked, Ended }
        // A level run's phases, in order: a pass's start, the fans and kinds a pass after the first refreshes, the places
        // listed and priced, their order, the candidates tried, the woken places left taken, and the level's triangles laid
        // out and its error measured.
        private enum RunPhase : byte { Pass, Fans, Kinds, Listed, Ordered, Tried, Woken, Laid, Measured, Ended }

        // Scratch every collapse reuses, a workspace the collapser takes (Workspace).
        private Workspace m_work = null!;
        private List<int> m_from = null!;
        // The places about the prepared fan, which every neighbour's link test reads (PrepareFrom, Links).
        private List<int> m_neighbours = null!;
        // The edge's two triangles of the collapse TryCollapse took last, which CommitTaken commits.
        private int m_first;
        private int m_second;
        private List<int> m_to = null!;
        private List<int> m_targetPlaces = null!;
        private List<int> m_features = null!;
        private List<int> m_seams = null!;
        // Sorted targets in independent runs. A commit invalidates the old source fan and
        // the old target fan: every edge whose topology or endpoint quadric changed touches one of them.
        // Price lists are contiguous within a page. Repricing one growing fan never relocates the other
        // vertices' lists, and the merge scope releases the pages together.
        private readonly List<OwnedBuffer<(double Cost, int Place)>> m_prices = [];
        private OwnedBuffer<(int Page, int Start, int Capacity, int Count, bool Ready)> m_priceRuns = null!;
        private List<int> m_samples = null!;
        private List<(int Triangle, double Distance)> m_choices = null!;
        private List<int> m_lineNeighbours = null!;
        private List<(int Sample, int Other, double Distance)> m_lineChoices = null!;
        private List<double> m_strays = null!;
        private List<Source> m_sources = null!;
        // The samples ListSources' first phase passed over (each one's sample, fan index, vertex and place), in listing
        // order, which its second phase lists without walking the fan's sample chains again.
        private List<(int Sample, int Index, int Vertex, int Place)> m_deferred = null!;

        private int m_source;
        private int m_sourcesListed;
        // The samples this collapser listed and measured and the copies it chose (CopyAt), which Levels adds to the
        // process's work (CountSamples).
        private long m_listedSamples;
        private long m_measuredSamples;
        private long m_copies;
        // The tries each test refused, indexed as Refusals, and the test that refused the try TryCollapse ran last.
        private readonly long[] m_refusals = new long[Refusals.Length];
        private int m_refusedBy;
        private readonly RentedScope? m_products;
        private bool m_linesListed;
        private int m_laidCount;

        // Lines' scratch: each fan triangle's corner and the places after it. The arrays grow in place of the workspace's,
        // which takes them back when the collapser gives it up.
        private int[] m_ringCorner = null!;
        private int[] m_ringNext = null!;
        private int[] m_ringAfter = null!;

        private int[] m_fanCorner = null!;
        private int[] m_fanNext = null!;
        private int[] m_fanAfter = null!;
        private int[] m_fanTwin = null!;

        // Scratch for Kind's current fan only; every endpoint it reads is cleared before indexing that fan.
        private OwnedBuffer<(int Outgoing, int Incoming)> m_fanEdges = null!;

        private Candidate[] m_measured = null!;
        private OriginalTriangle[] m_previous = null!;
        private int[] m_laid = null!;

        // The scratch of one collapser, refilled by each mesh's collapse and kept between them: a collapse takes a
        // workspace for its collapser and gives it back through Release, so the lists'
        // and arrays' growth is the process's, once, instead of every mesh's. A workspace holds what the last collapse
        // left in it, which Take empties; no member's contents carry from one collapse to the next.
        private sealed class Workspace {
            // The most entries a list may hold for the workspace to be kept: one that grew past it (a fan of many
            // thousands of samples) is left to the collector instead of held by the pool.
            private const int MostKept = (1 << 16);

            public readonly List<Vector3> Making = [];
            public readonly List<(int From, int To)> OtherCopies = [];
            public readonly Dictionary<(long Edge, uint Material), (double Distance, int Next)> ReverseEdges = [];
            public readonly List<int> From = [];
            public readonly List<int> Neighbours = [];
            public readonly List<int> To = [];
            public readonly List<int> TargetPlaces = [];
            public readonly List<int> Features = [];
            public readonly List<int> Seams = [];
            public readonly List<int> Samples = [];
            public readonly List<(int Triangle, double Distance)> Choices = [];
            public readonly List<int> LineNeighbours = [];
            public readonly List<(int Sample, int Other, double Distance)> LineChoices = [];
            public readonly List<double> Strays = [];
            public readonly List<Source> Sources = [];
            public readonly List<(int Sample, int Index, int Vertex, int Place)> Deferred = [];
            public int[] RingCorner = new int[16];
            public int[] RingNext = new int[16];
            public int[] RingAfter = new int[16];
            public int[] FanCorner = new int[16];
            public int[] FanNext = new int[16];
            public int[] FanAfter = new int[16];
            public int[] FanTwin = new int[16];
            public Candidate[] Measured = new Candidate[16];
            public OriginalTriangle[] Previous = new OriginalTriangle[16];
            public int[] Laid = new int[16];

            public void Empty() {
                Making.Clear();
                OtherCopies.Clear();
                ReverseEdges.Clear();
                From.Clear();
                Neighbours.Clear();
                To.Clear();
                TargetPlaces.Clear();
                Features.Clear();
                Seams.Clear();
                Samples.Clear();
                Choices.Clear();
                LineNeighbours.Clear();
                LineChoices.Clear();
                Strays.Clear();
                Sources.Clear();
                Deferred.Clear();
            }
            public bool Kept => ((Sources.Capacity <= MostKept) && (Deferred.Capacity <= MostKept) && (Samples.Capacity <= MostKept) && (Choices.Capacity <= MostKept) && (Measured.Length <= MostKept) && (ReverseEdges.Count <= MostKept));
        }

        private static readonly SharedPool<Workspace> Workspaces = new(create: static () => new Workspace());

        private void Take() {
            m_work = Workspaces.Rent();
            m_work.Empty();
            (m_making, m_otherCopies, m_reverseEdges) = (m_work.Making, m_work.OtherCopies, m_work.ReverseEdges);
            (m_from, m_neighbours, m_to, m_targetPlaces, m_features, m_seams) = (m_work.From, m_work.Neighbours, m_work.To, m_work.TargetPlaces, m_work.Features, m_work.Seams);
            (m_samples, m_choices, m_lineNeighbours, m_lineChoices, m_strays, m_sources, m_deferred) = (m_work.Samples, m_work.Choices, m_work.LineNeighbours, m_work.LineChoices, m_work.Strays, m_work.Sources, m_work.Deferred);
            (m_ringCorner, m_ringNext, m_ringAfter) = (m_work.RingCorner, m_work.RingNext, m_work.RingAfter);
            (m_fanCorner, m_fanNext, m_fanAfter, m_fanTwin) = (m_work.FanCorner, m_work.FanNext, m_work.FanAfter, m_work.FanTwin);
            (m_measured, m_previous, m_laid) = (m_work.Measured, m_work.Previous, m_work.Laid);
        }
        // Gives this collapser's workspace back to the pool once the collapse is over.
        public void Release() {
            m_siteWeld?.Dispose();
            m_siteWeld = null;
            var work = m_work;

            m_work = null!;
            (work.RingCorner, work.RingNext, work.RingAfter) = (m_ringCorner, m_ringNext, m_ringAfter);
            (work.FanCorner, work.FanNext, work.FanAfter, work.FanTwin) = (m_fanCorner, m_fanNext, m_fanAfter, m_fanTwin);
            (work.Measured, work.Previous, work.Laid) = (m_measured, m_previous, m_laid);
            if (work.Kept) { Workspaces.Return(item: work); }
        }

        public bool HasFeatures => (m_kind.GetSpan().Contains(value: Locked) || m_kind.GetSpan().Contains(value: Slides));

        // Each triangle's cluster (null for a mesh drawn whole), the clusters' count and boxes, which places their
        // triangles share, and whether those places are held: every clustered run holds them, and ReleaseSeams lets go.
        private readonly OwnedBuffer<int>? m_clusterOf;
        private int m_clusters;
        private Vector3[] m_clusterLow = [];
        private Vector3[] m_clusterHigh = [];
        private OwnedBuffer<bool> m_seam = null!;
        private bool m_seamsHeld;

        // Begins appending each cluster's triangles the latest level draws (its own, before the first run), cluster by
        // cluster: a run of zeros, which CountClusters fills.
        public void BeginCount(List<int> into) {
            m_countInto = into;
            m_countStart = into.Count;
            m_cursor = 0;
            for (var cluster = 0; (cluster < m_clusters); cluster++) { into.Add(item: 0); }
        }
        // Counts the triangles from where the last step stopped; true once every triangle is counted.
        public bool CountClusters(WorkBudget budget) {
            var into = m_countInto!;
            var done = 0;

            while (m_cursor < m_triangles) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var triangle = m_cursor++;

                if ((m_pass == 0) || m_alive[triangle]) { into[(m_countStart + m_clusterOf![triangle])]++; }
            }
            m_countInto = null;

            return true;
        }
        // The clusters' boxes, from the mesh's own triangles, and the runs CountClusters appended.
        public SdfMeshClusters Clusters(int clusters, List<int> runs) => new(high: m_clusterHigh[..clusters], low: m_clusterLow[..clusters], triangles: [.. runs]);
        // Begins letting the seams the clusters share move (ReleaseSeams): the levels after are collapsed and drawn whole.
        public void BeginRelease() {
            m_seamsHeld = false;
            m_cursor = -1;
        }
        // Lists the fans again, then sorts each seam into its kind; true once every seam is sorted.
        public bool ReleaseSeams(WorkBudget budget) {
            if (m_cursor < 0) {
                if (!Fans(budget: budget)) { return false; }
                m_cursor = 0;
            }

            var done = 0;

            while (m_cursor < m_places) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }

                var place = m_cursor++;

                if (m_seam[place]) { m_kind[place] = KindOf(penalize: false, place: place); }
            }

            return true;
        }

        // Every table is rented through the scope, which the caller disposes: a rented array can be longer than asked for, so
        // each read is bounded by the place, triangle or sample count, never the array's length. The tables the mesh's size
        // sizes are rented here; the loops that fill them, and the tables sized by what those loops count, are the setup's
        // phases (Setup), which read the planes of `held` while its caller keeps its need.
        public Collapser(in SdfMesh.Held held, bool preserveFeatures, RentedScope scope, double[] errors, double[] cosines, OwnedBuffer<int>? clusterOf) {
            var mesh = held.Mesh;

            Take();
            m_scope = scope;
            m_lines = scope.LongMap<(int First, int Last)>();
            m_products = mesh.Products;
            m_errors = errors;
            m_cosines = cosines;
            m_lineLimit = (preserveFeatures ? (Math.Max(val1: mesh.BakeCell.X, val2: Math.Max(val1: mesh.BakeCell.Y, val2: mesh.BakeCell.Z)) / 8.0) : double.PositiveInfinity);
            m_heldPositions = held.Positions;
            m_heldIndices = held.Indices;
            m_heldMaterials = held.TriangleMaterials;
            m_heldNormals = held.Normals;
            m_sites = mesh.BakedSites ?? default;
            m_placeOf = scope.Buffer<int>(length: m_heldPositions.Length);
            m_ownVertices = m_heldNormals.Length;
            // Lettering's strokes are as narrow as the levels it makes, so its normals keep their bound everywhere.
            m_waivesNormals = !preserveFeatures;
            m_carriesMaterials = !m_heldMaterials.IsEmpty;
            m_triangles = mesh.TriangleCount;
            m_corners = scope.Buffer<int>(length: (3 * m_triangles));
            m_cornerPlace = scope.Buffer<int>(length: (3 * m_triangles));
            m_materials = scope.Buffer<uint>(length: m_triangles);
            m_alive = scope.Buffer<bool>(length: m_triangles);
            m_clusterOf = clusterOf;
        }

        // Sets the collapser up from where the last step stopped: between its phases and inside each one's loop over the
        // mesh's vertices, corners, triangles, samples or places, and the feature walk's heap. True once it is set up.
        public bool Setup(WorkBudget budget) {
            while (m_setup != SetupPhase.Ended) {
                if (!SetupStep(budget: budget)) { return false; }
                if ((m_setup != SetupPhase.Ended) && budget.Spent) { return false; }
            }

            return true;
        }
        // Runs the setup phase under way until it ends and the next is entered (true), or stops at one of its resume points.
        private bool SetupStep(WorkBudget budget) => m_setup switch {
            SetupPhase.Places => SetPlaces(budget: budget),
            SetupPhase.Points => SetPoints(budget: budget),
            SetupPhase.Normals => SetNormals(budget: budget),
            SetupPhase.Corners => SetCorners(budget: budget),
            SetupPhase.Triangles => SetTriangles(budget: budget),
            SetupPhase.Clusters => SetClusters(budget: budget),
            SetupPhase.Seams => SetSeams(budget: budget),
            SetupPhase.Initialize => Initialize(budget),
            SetupPhase.Samples => SetSamples(budget: budget),
            SetupPhase.Tracked => SetTracked(budget: budget),
            SetupPhase.Fans => SetFans(budget: budget),
            SetupPhase.Kinds => SetKinds(budget: budget),
            SetupPhase.Faces => SetFaces(budget: budget),
            SetupPhase.Features => InitializeFeatures(budget),
            SetupPhase.Turns => SetTurns(budget: budget),
            SetupPhase.Joined => SetJoined(budget: budget),
            SetupPhase.Seeded => SetSeeded(budget: budget),
            SetupPhase.Edges => SetEdges(budget: budget),
            SetupPhase.Walked => SetWalked(budget: budget),
            _ => true,
        };
        // Enters a setup phase at the start of its loop.
        private bool Enter(SetupPhase phase) {
            m_setup = phase;
            m_cursor = 0;

            return true;
        }
        private bool SetPlaces(WorkBudget budget) {
            var sites = m_sites.Span;
            var vertices = m_heldPositions.Length;
            if (sites.IsEmpty) { m_siteWeld ??= new SdfMeshWeld(vertices, m_scope.Allocator, m_scope.Owner); }
            var done = 0;

            while (m_cursor < vertices) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var vertex = m_cursor++;

                var site = sites.IsEmpty ? m_siteWeld!.Site(m_heldPositions.Span[vertex], vertex) : sites[vertex];
                m_placeOf[vertex] = site == vertex ? m_places++ : m_placeOf[site];
            }
            m_siteWeld?.Dispose();
            m_siteWeld = null;
            m_point = m_scope.Buffer<Point>(length: m_places);

            return Enter(phase: SetupPhase.Points);
        }
        private bool SetPoints(WorkBudget budget) {
            var positions = m_heldPositions.Span;
            var done = 0;

            while (m_cursor < positions.Length) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var vertex = m_cursor++;

                m_point[m_placeOf[vertex]] = new Point { X = positions[vertex].X, Y = positions[vertex].Y, Z = positions[vertex].Z };
            }
            m_normals = m_scope.Buffer<Vector3>(length: m_ownVertices);

            return Enter(phase: SetupPhase.Normals);
        }
        private bool SetNormals(WorkBudget budget) =>
            (SdfMeshSteps.Copy(budget: budget, copied: ref m_cursor, destination: m_normals.GetSpan(), source: m_heldNormals.Span) && Enter(phase: SetupPhase.Corners));
        private bool SetCorners(WorkBudget budget) {
            var indices = m_heldIndices.Span;
            var done = 0;

            while (m_cursor < (3 * m_triangles)) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var corner = m_cursor++;

                m_corners[corner] = ((int)indices[corner]);
                m_cornerPlace[corner] = m_placeOf[m_corners[corner]];
            }

            return Enter(phase: SetupPhase.Triangles);
        }
        private bool SetTriangles(WorkBudget budget) {
            var materials = m_heldMaterials.Span;
            var done = 0;

            while (m_cursor < m_triangles) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var triangle = m_cursor++;

                m_materials[triangle] = (materials.IsEmpty ? 0u : materials[triangle]);
                m_alive[triangle] = Distinct(triangle: triangle);
                m_aliveTriangles += (m_alive[triangle] ? 1 : 0);
            }
            m_seam = m_scope.Buffer<bool>(length: m_places, clear: true);
            if (m_clusterOf is null) { return Tables(); }
            // A place the triangles of two clusters share is a seam, which stays put while the levels are clustered.
            m_seamFirst = m_scope.Buffer<int>(length: m_places);
            m_seamFirst.GetSpan()[..m_places].Fill(value: -1);

            return Enter(phase: SetupPhase.Clusters);
        }
        private bool SetClusters(WorkBudget budget) {
            var clusterOf = m_clusterOf!.GetSpan();
            var done = 0;

            while (m_cursor < clusterOf.Length) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }
                m_clusters = Math.Max(val1: m_clusters, val2: (clusterOf[m_cursor++] + 1));
            }
            m_clusterLow = new Vector3[m_clusters];
            m_clusterHigh = new Vector3[m_clusters];
            Array.Fill(array: m_clusterLow, value: new Vector3(value: float.PositiveInfinity));
            Array.Fill(array: m_clusterHigh, value: new Vector3(value: float.NegativeInfinity));

            return Enter(phase: SetupPhase.Seams);
        }
        private bool SetSeams(WorkBudget budget) {
            var positions = m_heldPositions.Span;
            var clusterOf = m_clusterOf!;
            var first = m_seamFirst;
            var done = 0;

            while (m_cursor < (3 * m_triangles)) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var corner = m_cursor++;
                var cluster = clusterOf[(corner / 3)];
                var place = m_cornerPlace[corner];
                var point = positions[m_corners[corner]];

                m_clusterLow[cluster] = Vector3.Min(value1: m_clusterLow[cluster], value2: point);
                m_clusterHigh[cluster] = Vector3.Max(value1: m_clusterHigh[cluster], value2: point);
                if (first[place] < 0) { first[place] = cluster; } else if (first[place] != cluster) { m_seam[place] = true; }
            }
            m_seamsHeld = true;

            return Tables();
        }
        // Rents the tables the places, triangles and vertices size, then enters the samples' listing.
        private bool Tables() {
            var scope = m_scope;
            var vertices = m_heldPositions.Length;

            m_rejected = scope.LongMap<long>(capacity: m_places);
            m_copiedRejected = scope.LongMap<long>();
            m_triangleRejected = scope.LongMap<TriangleKeep>();
            m_triangleStamps = scope.Buffer<int>(length: m_triangles);
            m_fanStart = scope.Buffer<int>(length: (m_places + 1));
            m_fan = scope.Buffer<int>(length: (3 * m_triangles));
            m_filled = scope.Buffer<int>(length: m_places);
            m_touched = scope.Buffer<int>(length: m_places);
            m_changed = scope.Buffer<int>(length: m_places);
            m_revisions = scope.Buffer<int>(length: m_places);
            m_fanEdges = scope.Buffer<(int, int)>(length: m_places);
            m_quiet = scope.Buffer<bool>(length: m_places);
            m_quietRevision = scope.Buffer<int>(length: m_places);
            m_quietThrough = scope.Buffer<int>(length: m_places);
            m_quietCost = scope.Buffer<double>(length: m_places);
            m_leftOut = scope.Buffer<int>(length: m_places);
            m_woken = scope.Buffer<(double, int)>(length: m_places);
            m_kind = scope.Buffer<byte>(length: m_places);
            m_slideTargets = scope.Buffer<int>(length: (SlideTargets * m_places));
            m_slideCounts = scope.Buffer<int>(length: m_places);
            m_priceRuns = scope.Buffer<(int, int, int, int, bool)>(length: m_places);
            m_candidateKeys = scope.Buffer<(double, int)>(length: m_places);
            m_candidateScratch = scope.Buffer<(double, int)>(length: m_places);
            m_quadrics = scope.Buffer<double>(length: (10 * m_places));
            m_tracked = scope.Buffer<int>(length: m_triangles);
            m_stray = scope.Buffer<double>(length: m_triangles);
            m_lineX = scope.RentList<double>(capacity: ((m_places / 4) + 16));
            m_lineY = scope.RentList<double>(capacity: ((m_places / 4) + 16));
            m_lineZ = scope.RentList<double>(capacity: ((m_places / 4) + 16));
            m_lineDistance = scope.RentList<double>(capacity: ((m_places / 4) + 16));
            m_lineNext = scope.RentList<int>(capacity: ((m_places / 4) + 16));

            // A vertex's first material is a sample at once; only a vertex whose triangles carry a second material asks the
            // set, so the samples keep their first-corner order.
            m_firstMaterial = scope.Buffer<uint>(length: vertices);
            m_hasMaterial = scope.Buffer<bool>(length: vertices);
            m_sampleOf = [];
            m_sampleTriangles = scope.RentList<int>(capacity: vertices);
            m_sampleVertices = scope.RentList<int>(capacity: vertices);

            return Enter(phase: SetupPhase.Initialize);
        }

        // Initialize the wide per-place tables in pages. A single large level can otherwise fault in the
        // complete quadrics, fan and revision planes before the first candidate even reaches a resume point.
        private bool Initialize(WorkBudget budget) {
            var length = Math.Max(m_heldPositions.Length, m_triangles);
            while (m_cursor < length) {
                var end = Math.Min(length, m_cursor + 1024);
                var places = Math.Min(end, m_places) - m_cursor;
                if (places > 0) {
                    m_touched.AsSpan(m_cursor, places).Clear();
                    m_changed.AsSpan(m_cursor, places).Clear();
                    m_revisions.AsSpan(m_cursor, places).Clear();
                    m_quiet.AsSpan(m_cursor, places).Clear();
                    m_leftOut.AsSpan(m_cursor, places).Clear();
                    m_kind.AsSpan(m_cursor, places).Clear();
                    m_slideTargets.AsSpan(m_cursor * SlideTargets, places * SlideTargets).Clear();
                    m_slideCounts.AsSpan(m_cursor, places).Clear();
                    m_priceRuns.AsSpan(m_cursor, places).Clear();
                    m_quadrics.AsSpan(m_cursor * 10, places * 10).Clear();
                }
                if (m_cursor < m_triangles) {
                    var triangles = Math.Min(end, m_triangles) - m_cursor;
                    m_triangleStamps.AsSpan(m_cursor, triangles).Clear();
                    m_tracked.AsSpan(m_cursor, triangles).Fill(-1);
                    m_stray.AsSpan(m_cursor, triangles).Clear();
                }
                if (m_cursor < m_hasMaterial.Length) {
                    m_hasMaterial.AsSpan(m_cursor, Math.Min(end, m_hasMaterial.Length) - m_cursor).Clear();
                }
                m_cursor = end;
                if (m_cursor < length && budget.Spent) { return false; }
            }
            return Enter(phase: SetupPhase.Samples);
        }
        private bool SetSamples(WorkBudget budget) {
            var done = 0;

            while (m_cursor < m_triangles) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }

                var triangle = m_cursor++;

                if (!m_alive[triangle]) { continue; }

                var material = m_materials[triangle];

                for (var corner = 0; (corner < 3); corner++) {
                    var vertex = m_corners[((3 * triangle) + corner)];
                    var fresh = !m_hasMaterial[vertex];

                    if (fresh) {
                        m_hasMaterial[vertex] = true;
                        m_firstMaterial[vertex] = material;
                    } else if (m_firstMaterial[vertex] != material) {
                        fresh = m_sampleOf!.Add(item: (vertex, material));
                    }
                    if (fresh) {
                        m_sampleTriangles.Add(item: triangle);
                        m_sampleVertices.Add(item: vertex);
                    }
                }
            }

            var samples = m_sampleTriangles.Length;

            m_sampleOf = null;
            m_sampleCount = samples;
            m_sampleVertex = m_scope.Buffer<int>(length: samples);
            m_sampleVertices.GetSpan().CopyTo(destination: m_sampleVertex.GetSpan());
            m_sampleMaterial = m_scope.Buffer<uint>(length: samples);
            m_sampleDistance = m_scope.Buffer<double>(length: samples, clear: true);
            m_sampleNext = m_scope.Buffer<int>(length: samples);

            return Enter(phase: SetupPhase.Tracked);
        }
        private bool SetTracked(WorkBudget budget) {
            var done = 0;

            while (m_cursor < m_sampleCount) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var sample = m_cursor++;

                m_sampleMaterial[sample] = m_materials[m_sampleTriangles[sample]];
                Track(sample: sample, triangle: m_sampleTriangles[sample]);
            }

            return Enter(phase: SetupPhase.Fans);
        }
        private bool SetFans(WorkBudget budget) => (Fans(budget: budget) && Enter(phase: SetupPhase.Kinds));
        private bool SetKinds(WorkBudget budget) {
            var done = 0;

            while (m_cursor < m_places) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }

                var place = m_cursor++;

                m_kind[place] = Kind(penalize: true, place: place);
                Lines(fan: Alive(fan: m_from, place: place), into: m_lineNeighbours, place: place);
                for (var at = 0; (at < m_lineNeighbours.Count); at++) {
                    var other = m_lineNeighbours[at];

                    if (at == 0) { AddLine(a: place, b: other, x: m_point[place].X, y: m_point[place].Y, z: m_point[place].Z); }
                    if (place < other) { AddLine(a: place, b: other, x: (0.5 * (m_point[place].X + m_point[other].X)), y: (0.5 * (m_point[place].Y + m_point[other].Y)), z: (0.5 * (m_point[place].Z + m_point[other].Z))); }
                }
            }

            return Enter(phase: SetupPhase.Faces);
        }
        private bool SetFaces(WorkBudget budget) {
            var done = 0;

            while (m_cursor < m_triangles) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }

                var triangle = m_cursor++;

                if (m_alive[triangle]) { AddFace(triangle: triangle); }
            }
            m_feature = m_scope.Buffer<double>(length: m_places);
            if (!m_waivesNormals) { return Enter(phase: SetupPhase.Ended); }
            FeatureTables();
            return Enter(phase: SetupPhase.Features);
        }
        /// <summary>Gets the vertices the collapses made past the mesh's own.</summary>
        public int MadeVertices => m_madeVertices.Count;

        // Writes each made vertex's position (its place's) and normal, in the order the vertex ids past the mesh's own name
        // them, from `written` on; true once every one is written.
        public bool WriteMade(Span<Vector3> positions, Span<Vector3> normals, ref int written, WorkBudget budget) {
            var done = 0;

            while (written < m_madeVertices.Count) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var at = written++;
                var (place, normal) = m_madeVertices[at];

                positions[at] = new Vector3(x: ((float)m_point[place].X), y: ((float)m_point[place].Y), z: ((float)m_point[place].Z));
                normals[at] = normal;
            }

            return true;
        }

        // Each place's distance along the mesh's edges to a second distinct sharp turn (or a corner where three or more sharp
        // creases meet, or a sharp bend along a crease): a single crease between broad faces keeps its level's normal bound,
        // while a corner or a plate/bevel thinner than the level's error waives it once the error spans both turns.
        //
        // A distance is only ever compared below a level's error (Shades), so one at or past the coarsest level's error
        // reads as no feature at all, and the search never walks a path that long: every distance below it is still exact,
        // since edge lengths are never negative and so every step of a path shorter than the reach is shorter too, while a
        // place no such path reaches keeps an infinite distance in place of a longer one. Its walk is a band of the reach
        // about the mesh's sharp turns rather than the whole surface.
        //
        // Its tables are rented first (FeatureTables); then each place's turns are read (SetTurns, which also starts the
        // union-find), the turn lines joined (SetJoined), the walk seeded at the turns (SetSeeded) and along short sharp
        // edges (SetEdges), and walked (SetWalked), each loop resuming where a step stopped.
        private void FeatureTables() {
            var scope = m_scope;

            m_reach = m_errors[^1];
            m_sharp = Math.Cos(d: ((SharpDegrees * Math.PI) / 180.0));
            m_d1 = scope.Buffer<double>(length: m_places);
            m_label1 = scope.Buffer<int>(length: m_places);
            m_parent = scope.Buffer<int>(length: m_places);
            m_n0 = scope.Buffer<int>(length: m_places);
            m_n1 = scope.Buffer<int>(length: m_places);
            m_sharpDegree = scope.Buffer<int>(length: m_places);
            m_splitSharp = scope.Buffer<bool>(length: m_places);
            m_isCorner = scope.Buffer<bool>(length: m_places);
            m_heap = scope.Buffer<(double Distance, int Place, int Label)>(length: ((18 * m_triangles) + (3 * m_places)));
            m_heapCount = 0;
        }

        private bool InitializeFeatures(WorkBudget budget) {
            while (m_cursor < m_places) {
                var count = Math.Min(m_places - m_cursor, 2048);
                m_sharpDegree.AsSpan(m_cursor, count).Clear();
                m_splitSharp.AsSpan(m_cursor, count).Clear();
                m_isCorner.AsSpan(m_cursor, count).Clear();
                m_d1.AsSpan(m_cursor, count).Fill(double.PositiveInfinity);
                m_feature.AsSpan(m_cursor, count).Fill(double.PositiveInfinity);
                m_label1.AsSpan(m_cursor, count).Fill(-2);
                m_n0.AsSpan(m_cursor, count).Fill(-1);
                m_n1.AsSpan(m_cursor, count).Fill(-1);
                m_cursor += count;
                if (m_cursor < m_places && budget.Spent) { return false; }
            }
            return Enter(phase: SetupPhase.Turns);
        }

        private static int Root(Span<int> roots, int at) {
            while (roots[at] != at) {
                at = roots[at] = roots[roots[at]];
            }

            return at;
        }
        private bool SetTurns(WorkBudget budget) {
            var sharp = m_sharp;
            var parent = m_parent.GetSpan();
            var n0 = m_n0.GetSpan();
            var n1 = m_n1.GetSpan();
            var degree = m_sharpDegree.GetSpan();
            var splitSharp = m_splitSharp.GetSpan();
            var isCorner = m_isCorner.GetSpan();
            var done = 0;

            while (m_cursor < m_places) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }

                var place = m_cursor++;

                // The union-find starts with every place its own root; no turn read here reads it.
                parent[place] = place;

                var fan = Alive(fan: m_from, place: place);
                var fanCount = fan.Count;
                var first = -1;

                if (m_fanCorner.Length < fanCount) {
                    m_fanCorner = new int[(2 * fanCount)];
                    m_fanNext = new int[(2 * fanCount)];
                    m_fanAfter = new int[(2 * fanCount)];
                    m_fanTwin = new int[(2 * fanCount)];
                }
                for (var at = 0; (at < fanCount); at++) {
                    var triangle = fan[at];
                    var (corner, next, after) = Around(place: place, triangle: triangle);
                    var copy = m_corners[corner];

                    (m_fanCorner[at], m_fanNext[at], m_fanAfter[at]) = (corner, next, after);
                    m_fanEdges[next] = (-1, -1);
                    m_fanEdges[after] = (-1, -1);
                    if (first < 0) {
                        first = copy;
                    } else if (!splitSharp[place] && (copy != first) && Parts(a: m_normals[first], b: m_normals[copy], sharp: sharp)) {
                        splitSharp[place] = true;
                    }
                }
                for (var at = 0; (at < fanCount); at++) {
                    ref var next = ref m_fanEdges[m_fanNext[at]];
                    ref var after = ref m_fanEdges[m_fanAfter[at]];

                    next.Outgoing = ((next.Outgoing == -1) ? at : -2);
                    after.Incoming = ((after.Incoming == -1) ? at : -2);
                }
                for (var at = 0; (at < fanCount); at++) {
                    var next = m_fanNext[at];
                    var edge = m_fanEdges[next];

                    if ((edge.Outgoing < 0) || (edge.Incoming < 0)) { continue; }

                    var cOut = m_corners[m_fanCorner[at]];
                    var cIn = m_corners[m_fanCorner[edge.Incoming]];
                    var cNextOut = m_corners[NextCorner(corner: m_fanCorner[at])];
                    var cNextIn = m_corners[PreviousCorner(corner: m_fanCorner[edge.Incoming])];

                    if (!(((cOut != cIn) && Parts(a: m_normals[cOut], b: m_normals[cIn], sharp: sharp)) ||
                        ((cNextOut != cNextIn) && Parts(a: m_normals[cNextOut], b: m_normals[cNextIn], sharp: sharp)))) {
                        continue;
                    }
                    if ((next == n0[place]) || (next == n1[place])) { continue; }
                    if (degree[place] == 0) {
                        n0[place] = next;
                    } else if (degree[place] == 1) {
                        n1[place] = next;
                    }
                    degree[place]++;
                }
                if ((degree[place] >= 3) || ((degree[place] == 0) && splitSharp[place])) {
                    isCorner[place] = true;
                } else if (degree[place] == 2) {
                    var (a, b) = (n0[place], n1[place]);
                    var (v0x, v0y, v0z) = ((m_point[place].X - m_point[a].X), (m_point[place].Y - m_point[a].Y), (m_point[place].Z - m_point[a].Z));
                    var (v1x, v1y, v1z) = ((m_point[b].X - m_point[place].X), (m_point[b].Y - m_point[place].Y), (m_point[b].Z - m_point[place].Z));
                    var len0 = Math.Sqrt(d: (((v0x * v0x) + (v0y * v0y)) + (v0z * v0z)));
                    var len1 = Math.Sqrt(d: (((v1x * v1x) + (v1y * v1y)) + (v1z * v1z)));

                    if ((((v0x * v1x) + (v0y * v1y)) + (v0z * v1z)) < ((sharp * len0) * len1)) {
                        isCorner[place] = true;
                    }
                }
            }

            return Enter(phase: SetupPhase.Joined);
        }
        private bool SetJoined(WorkBudget budget) {
            var parent = m_parent.GetSpan();
            var n0 = m_n0.GetSpan();
            var n1 = m_n1.GetSpan();
            var degree = m_sharpDegree.GetSpan();
            var isCorner = m_isCorner.GetSpan();
            var done = 0;

            while (m_cursor < m_places) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var place = m_cursor++;

                if (isCorner[place] || (degree[place] is not (1 or 2))) { continue; }
                foreach (var other in (ReadOnlySpan<int>)[n0[place], n1[place]]) {
                    if ((other >= 0) && !isCorner[other] && (degree[other] is 1 or 2)) {
                        parent[Root(at: other, roots: parent)] = Root(at: place, roots: parent);
                    }
                }
            }

            return Enter(phase: SetupPhase.Seeded);
        }
        private bool SetSeeded(WorkBudget budget) {
            var d2 = m_feature.GetSpan()[..m_places];
            var d1 = m_d1.GetSpan();
            var label1 = m_label1.GetSpan();
            var parent = m_parent.GetSpan();
            var degree = m_sharpDegree.GetSpan();
            var splitSharp = m_splitSharp.GetSpan();
            var isCorner = m_isCorner.GetSpan();
            var heap = m_heap.GetSpan();
            var done = 0;

            while (m_cursor < m_places) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var place = m_cursor++;

                if (isCorner[place]) {
                    d1[place] = 0.0;
                    d2[place] = 0.0;
                    label1[place] = -1;
                    BinaryHeap.Push(count: ref m_heapCount, heap: heap, item: (0.0, place, -1), order: default(FeatureStepOrder));
                } else if ((degree[place] > 0) || splitSharp[place]) {
                    var root = Root(at: place, roots: parent);

                    d1[place] = 0.0;
                    label1[place] = root;
                    BinaryHeap.Push(count: ref m_heapCount, heap: heap, item: (0.0, place, root), order: default(FeatureStepOrder));
                }
            }

            return Enter(phase: SetupPhase.Edges);
        }
        private bool SetEdges(WorkBudget budget) {
            var (reach, sharp) = (m_reach, m_sharp);
            var d2 = m_feature.GetSpan()[..m_places];
            var heap = m_heap.GetSpan();
            var done = 0;

            while (m_cursor < (3 * m_triangles)) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var corner = m_cursor++;
                var other = NextCorner(corner: corner);

                if (!m_alive[(corner / 3)] || !Parts(a: m_normals[m_corners[corner]], b: m_normals[m_corners[other]], sharp: sharp)) { continue; }

                var u = m_cornerPlace[corner];
                var v = m_cornerPlace[other];
                var (dx, dy, dz) = ((m_point[u].X - m_point[v].X), (m_point[u].Y - m_point[v].Y), (m_point[u].Z - m_point[v].Z));
                var edgeLength = Math.Sqrt(d: (((dx * dx) + (dy * dy)) + (dz * dz)));

                if (edgeLength >= reach) { continue; }
                foreach (var place in (ReadOnlySpan<int>)[u, v]) {
                    if (edgeLength < d2[place]) {
                        d2[place] = edgeLength;
                        BinaryHeap.Push(count: ref m_heapCount, heap: heap, item: (edgeLength, place, -1), order: default(FeatureStepOrder));
                    }
                }
            }

            return Enter(phase: SetupPhase.Walked);
        }
        private bool SetWalked(WorkBudget budget) {
            var reach = m_reach;
            var d2 = m_feature.GetSpan()[..m_places];
            var d1 = m_d1.GetSpan();
            var label1 = m_label1.GetSpan();
            var heap = m_heap.GetSpan();
            var done = 0;

            while (m_heapCount > 0) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }

                var (distance, place, label) = BinaryHeap.Pop(count: ref m_heapCount, heap: heap, order: default(FeatureStepOrder));

                if (label < 0) {
                    if (distance > d2[place]) { continue; }
                } else if (label == label1[place]) {
                    if (distance > d1[place]) { continue; }
                } else if (distance > d2[place]) {
                    continue;
                }
                foreach (var triangle in Alive(fan: m_from, place: place)) {
                    var (_, next, after) = Around(place: place, triangle: triangle);

                    foreach (var other in (ReadOnlySpan<int>)[next, after]) {
                        var (dx, dy, dz) = ((m_point[place].X - m_point[other].X), (m_point[place].Y - m_point[other].Y), (m_point[place].Z - m_point[other].Z));
                        var through = (distance + Math.Sqrt(d: (((dx * dx) + (dy * dy)) + (dz * dz))));

                        if (through >= reach) { continue; }
                        if (label < 0) {
                            if (through < d2[other]) {
                                d2[other] = through;
                                BinaryHeap.Push(count: ref m_heapCount, heap: heap, item: (through, other, -1), order: default(FeatureStepOrder));
                            }
                        } else if (label == label1[other]) {
                            if (through < d1[other]) {
                                d1[other] = through;
                                BinaryHeap.Push(count: ref m_heapCount, heap: heap, item: (through, other, label), order: default(FeatureStepOrder));
                            }
                        } else if (through < d1[other]) {
                            if ((label1[other] >= 0) && (d1[other] < d2[other])) {
                                d2[other] = d1[other];
                            }
                            d1[other] = through;
                            label1[other] = label;
                            BinaryHeap.Push(count: ref m_heapCount, heap: heap, item: (through, other, label), order: default(FeatureStepOrder));
                        } else if (through < d2[other]) {
                            d2[other] = through;
                            BinaryHeap.Push(count: ref m_heapCount, heap: heap, item: (through, other, label), order: default(FeatureStepOrder));
                        }
                    }
                }
            }

            return Enter(phase: SetupPhase.Ended);
        }
        private readonly struct FeatureStepOrder : IComparer<(double Distance, int Place, int Label)> {
            public int Compare((double Distance, int Place, int Label) x, (double Distance, int Place, int Label) y) {
                var c = x.Distance.CompareTo(value: y.Distance);

                return ((c != 0) ? c : ((x.Place != y.Place) ? x.Place.CompareTo(value: y.Place) : x.Label.CompareTo(value: y.Label)));
            }
        }
        // Whether two normals part by more than the angle whose cosine is sharp.
        private static bool Parts(Vector3 a, Vector3 b, double sharp) => (Vector3.Dot(vector1: a, vector2: b) < (sharp * a.Length() * b.Length()));

        // The passes run so far, every level's.
        public int PassesRun => m_pass;

        /// <summary>Gets the level the run begun last made, once <see cref="Run"/> has answered <see langword="true"/>; null
        /// for none.</summary>
        public SdfMeshLevel? Made { get; private set; }

        // Begins a level's run (Run). Levels run in order, each from the state the finer one left: the budget a refusal is
        // keyed by is the level plus one.
        public void BeginRun(int kept, int level) {
            m_runError = m_errors[level];
            m_runCosine = m_cosines[level];
            m_runTarget = (KeptShare * kept);
            m_runBefore = m_aliveTriangles;
            m_runRemoved = 0;
            m_runPass = 0;
            Made = null;
            // A refusal of the shape or the link reads no budget and stands into the next level while its revisions do;
            // a measured refusal stands through the budgets its measure showed cannot take it.
            m_budget = (level + 1);
            m_copiedRejected.Clear();
            m_run = RunPhase.Pass;
        }
        // Collapses until no pass takes enough within the level's bounds, then makes the level the alive triangles make
        // (Made), or none, with no plane laid out, when they are more than KeptShare of `kept`, the triangles of the level
        // before, or when a pass shows they will be (Short), which stops the level there. Runs from where the last step
        // stopped: between its phases, and inside each pass's loops over the places, its candidates and its woken places,
        // and the level's layout. True once the level is made or refused.
        public bool Run(WorkBudget budget) {
            while (m_run != RunPhase.Ended) {
                if (!RunStep(budget: budget)) { return false; }
                if ((m_run != RunPhase.Ended) && budget.Spent) { return false; }
            }

            return true;
        }
        // Runs the run's phase under way until it ends and the next is entered (true), or stops at one of its resume points.
        private bool RunStep(WorkBudget budget) => m_run switch {
            RunPhase.Pass => StartPass(),
            RunPhase.Fans => RefreshFans(budget: budget),
            RunPhase.Kinds => RefreshKinds(budget: budget),
            RunPhase.Listed => ListPlaces(budget: budget),
            RunPhase.Ordered => OrderPlaces(budget: budget),
            RunPhase.Tried => TryPlaces(budget: budget),
            RunPhase.Woken => TakeWokenLeft(budget: budget),
            RunPhase.Laid => LayLevel(budget: budget),
            RunPhase.Measured => MeasureLevel(budget: budget),
            _ => true,
        };
        // Enters a run phase at the start of its loop.
        private bool Enter(RunPhase phase) {
            m_run = phase;
            m_cursor = 0;

            return true;
        }
        // Starts the level's next pass, or ends its passes after the last. The constructor's lists and kinds stand for the
        // first pass; later, a place no collapse changed keeps its triangles and its kind.
        private bool StartPass() {
            if (m_runPass >= MaxPasses) { return EndPasses(); }

            return ((m_pass > 0) ? Enter(phase: RunPhase.Fans) : BeginPass());
        }
        private bool RefreshFans(WorkBudget budget) => (Fans(budget: budget) && Enter(phase: RunPhase.Kinds));
        private bool RefreshKinds(WorkBudget budget) {
            var done = 0;

            while (m_cursor < m_places) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }

                var place = m_cursor++;

                if ((m_touched[place] == m_pass) || (m_changed[place] == m_pass)) { m_kind[place] = Kind(penalize: false, place: place); }
            }

            return BeginPass();
        }
        // A pass lists every place that may move by its cheapest target's cost, orders them, and tries them cheapest first.
        private bool BeginPass() {
            m_pass++;
            m_listed = 0;
            m_leftQuiet = 0L;
            m_wokenCount = 0;

            return Enter(phase: RunPhase.Listed);
        }
        private bool ListPlaces(WorkBudget budget) {
            var done = 0;

            while (m_cursor < m_places) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }

                var place = m_cursor++;

                if (m_kind[place] == Locked) { continue; }

                var prices = Prices(place);
                var cost = (prices.IsEmpty ? double.PositiveInfinity : prices[0].Cost);

                // A quiet place still quiet would skip every target by its kept refusals: the pass leaves it out, and a
                // commit that moves its revision wakes it at its turn (Wake).
                if (m_quiet[place] && (m_quietRevision[place] == m_revisions[place]) && (m_budget <= m_quietThrough[place])) {
                    m_quietCost[place] = cost;
                    m_leftOut[place] = m_pass;
                    m_leftQuiet++;
                    continue;
                }
                m_quiet[place] = false;
                m_candidateKeys[m_listed] = (cost, place);
                m_listed++;
            }
            m_candidateSort = new(count: m_listed);

            return Enter(phase: RunPhase.Ordered);
        }
        // Candidates are taken in one total order, cheapest first and the lower place among equal costs, so where a
        // candidate stands never depends on which other places are listed (a woken place's turn, Wake); no two share a
        // place, so the stepped sort leaves the order a whole sort does.
        private bool OrderPlaces(WorkBudget budget) {
            if (!m_candidateSort.Advance(budget: budget, items: m_candidateKeys.GetSpan(), scratch: m_candidateScratch.GetSpan())) { return false; }
            m_passTaken = 0;
            m_passTried = 0L;

            return Enter(phase: RunPhase.Tried);
        }
        // Takes the candidates in order, each after the woken places whose turn comes before its own: one place a step of
        // the loop.
        private bool TryPlaces(WorkBudget budget) {
            var done = 0;

            while (m_cursor < m_listed) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Each)) { return false; }
                if (TakeWoken(before: m_candidateKeys[m_cursor], cosine: m_runCosine, error: m_runError)) { continue; }

                var key = m_candidateKeys[m_cursor++];
                var place = key.Place;

                m_taking = key;
                if (m_touched[place] == m_pass) { continue; }
                if ((m_changed[place] == m_pass) && ((m_kind[place] = Kind(penalize: false, place: place)) == Locked)) { continue; }
                m_passTaken += TryPlace(cosine: m_runCosine, error: m_runError, place: place, tried: ref m_passTried);
            }

            return Enter(phase: RunPhase.Woken);
        }
        // Takes the woken places left after the last candidate, then counts the pass and starts the next, or ends the
        // level's passes where this one took too few or shows the level will not be kept (Short).
        private bool TakeWokenLeft(WorkBudget budget) {
            var done = 0;

            while (true) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Each)) { return false; }
                if (!TakeWoken(before: (double.PositiveInfinity, int.MaxValue), cosine: m_runCosine, error: m_runError)) { break; }
            }
            ProcessWork.Count(kind: Passes);
            ProcessWork.Add(amount: m_listed, kind: Priced);
            ProcessWork.Add(amount: m_passTried, kind: Tried);
            ProcessWork.Add(amount: m_passTaken, kind: Taken);
            ProcessWork.Add(amount: m_leftQuiet, kind: Quiet);

            var taken = m_passTaken;

            if ((taken == 0) || (taken < (m_aliveTriangles / (2 * TailShare)))) { return EndPasses(); }

            var removedNow = (m_runBefore - m_aliveTriangles);

            if (Short(alive: m_aliveTriangles, previous: m_runRemoved, removed: removedNow, target: m_runTarget)) {
                ProcessWork.Count(kind: Stopped);
                Made = null;

                return Enter(phase: RunPhase.Ended);
            }
            (m_runRemoved, m_runBefore) = (removedNow, m_aliveTriangles);
            m_runPass++;

            return Enter(phase: RunPhase.Pass);
        }
        // Ends the level's passes: no level where the alive triangles are more than its kept target, else the level's planes
        // laid out.
        private bool EndPasses() {
            if (m_aliveTriangles > m_runTarget) {
                Made = null;

                return Enter(phase: RunPhase.Ended);
            }
            m_levelIndices = RentedScope.Allocate<uint>(m_products, 3 * m_aliveTriangles);
            m_levelMaterials = RentedScope.Allocate<uint>(m_products, m_carriesMaterials ? m_aliveTriangles : 0);
            m_levelAt = 0;

            return Enter(phase: RunPhase.Laid);
        }
        private bool LayLevel(WorkBudget budget) {
            var indices = m_levelIndices.Span;
            var materials = m_levelMaterials.Span;
            var done = 0;

            while (m_cursor < m_triangles) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var triangle = m_cursor++;

                if (!m_alive[triangle]) { continue; }

                indices[(3 * m_levelAt)] = ((uint)m_corners[(3 * triangle)]);
                indices[((3 * m_levelAt) + 1)] = ((uint)m_corners[((3 * triangle) + 1)]);
                indices[((3 * m_levelAt) + 2)] = ((uint)m_corners[((3 * triangle) + 2)]);
                if (m_carriesMaterials) { materials[m_levelAt] = m_materials[triangle]; }
                m_levelAt++;
            }
            m_largest = 0.0;

            return Enter(phase: RunPhase.Measured);
        }
        // The level's error: the largest distance its samples, its line samples and its alive triangles' strays measured,
        // read in that order as one run of items.
        private bool MeasureLevel(WorkBudget budget) {
            var samples = m_sampleDistance.GetSpan()[..m_sampleCount];
            var lines = m_lineDistance.GetSpan();
            var end = ((samples.Length + lines.Length) + m_triangles);
            var done = 0;

            while (m_cursor < end) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var at = m_cursor++;

                if (at < samples.Length) {
                    m_largest = Math.Max(val1: m_largest, val2: samples[at]);
                } else if (at < (samples.Length + lines.Length)) {
                    m_largest = Math.Max(val1: m_largest, val2: lines[(at - samples.Length)]);
                } else {
                    var triangle = (at - (samples.Length + lines.Length));

                    m_largest = (m_alive[triangle] ? Math.Max(val1: m_largest, val2: m_stray[triangle]) : m_largest);
                }
            }
            Made = new SdfMeshLevel(Error: ((float)m_largest), Indices: m_levelIndices, TriangleMaterials: m_levelMaterials);

            return Enter(phase: RunPhase.Ended);
        }

        // Whether a level still above its kept share (`target` triangles) after a pass will end above it. The passes still
        // to run are projected as a geometric tail of the triangles this pass removed (`removed`), each pass removing the
        // share of the one before that this pass removed of the pass before it (`previous`, zero for a level's first pass),
        // or ShortRatio where that is larger or unknown; the tail counts ShortMargin times over, plus ShortSlack triangles
        // for the few collapses a small mesh's last passes take one or two at a time.
        private static bool Short(int alive, int removed, int previous, double target) {
            if (alive <= target) { return false; }

            var ratio = ((previous > 0) ? Math.Min(val1: ((double)removed / previous), val2: ShortRatio) : ShortRatio);

            return ((alive - ((ShortMargin * removed * (ratio / (1.0 - ratio))) + ShortSlack)) > target);
        }

        // Quiet places: a place whose last turn skipped or refused every target, each refusal kept by the place's own
        // revision and the level's budget alone (no link or copied refusal, no target skipped as touched), skips
        // every target again until its revision moves or the budget passes what its measured refusals stand through.
        //
        // Invariant: a pass that leaves quiet places out takes exactly the collapses and refusals a pass listing them
        // takes. At its turn a listed quiet place tries nothing and writes nothing, and only Commit moves a revision; a
        // commit that moves a left-out place's revision wakes it (Wake), and the pass takes it at the turn its listed
        // key would have had, the order being total (cost, then place), or not at all if that turn has passed, where the
        // listed place stood quiet. Enforced by the one revision writer, Commit, calling Wake, and by TryPlace alone
        // making a place quiet. Where it stops: a new input a kept refusal reads beyond the place's revision and the
        // budget (a link or copied refusal reads the target's revision, so a place holding one never goes quiet; a fold
        // or facing refusal reads triangles of the place's fan and their order in it, and every change to those moves
        // the place's revision) must wake or disqualify the place here.

        // Takes the cheapest woken place when its turn comes before `before`, counting what it takes and tries into the
        // pass's; false, taking none, when no woken place's turn does.
        private bool TakeWoken(in (double Cost, int Place) before, double error, double cosine) {
            if ((m_wokenCount == 0) || (m_woken[0].CompareTo(other: before) >= 0)) { return false; }

            var key = BinaryHeap.Pop(count: ref m_wokenCount, heap: m_woken.GetSpan(), order: default(ItemThenIndexOrder<double>));
            var place = key.Place;

            m_taking = key;
            if (m_touched[place] == m_pass) { return true; }
            if ((m_changed[place] == m_pass) && ((m_kind[place] = Kind(penalize: false, place: place)) == Locked)) { return true; }
            m_passTaken += TryPlace(cosine: cosine, error: error, place: place, tried: ref m_passTried);

            return true;
        }
        // Wakes a quiet place whose revision a commit moved: one the pass left out takes its turn later in the pass when
        // that turn is still to come.
        private void Wake(int place) {
            if (!m_quiet[place]) { return; }
            m_quiet[place] = false;
            if (m_leftOut[place] != m_pass) { return; }
            m_leftOut[place] = 0;

            var key = (m_quietCost[place], place);

            if (key.CompareTo(other: m_taking) > 0) { BinaryHeap.Push(count: ref m_wokenCount, heap: m_woken.GetSpan(), item: key, order: default(ItemThenIndexOrder<double>)); }
        }
        // Tries a place's targets cheapest first, taking the first collapse every bound holds and keeping each refusal
        // until what it read changes; returns 1 when it took one, and makes the place quiet when every refusal it kept
        // stands on its own revision and the budget alone.
        private int TryPlace(int place, double error, double cosine, ref long tried) {
            var prepared = false;
            var quiet = true;
            var through = int.MaxValue;

            foreach (var (_, target) in Prices(place)) {
                if (m_touched[target] == m_pass) { quiet = false; continue; }
                if (Refused(from: place, rejected: out var rejected, to: target)) {
                    var low = PackedIntPair.Low(value: rejected);

                    quiet &= (low < 0);
                    through = ((low < AnyRevision) ? Math.Min(val1: through, val2: (AnyRevision - low)) : through);
                    continue;
                }
                if (!prepared) { PrepareFrom(place); prepared = true; }

                var outcome = TryCollapse(cosine: cosine, error: error, from: place, to: target);

                tried++;
                if (outcome == Outcome.Taken) {
                    CommitTaken(from: place, to: target);
                    return 1;
                }
                m_refusals[m_refusedBy]++;
                // A refusal that read the neighbour's vertices (a corner's third face matched to one) is kept by both
                // revisions, through this level alone (m_copiedRejected).
                if (outcome == Outcome.RefusedCopied) {
                    m_copiedRejected.Set(key: PackedIntPair.Pack(high: place, low: target), value: PackedIntPair.Pack(high: m_revisions[place], low: m_revisions[target]));
                    quiet = false;
                    continue;
                }
                var word = outcome switch {
                    Outcome.RefusedLinks => m_revisions[target],
                    Outcome.RefusedMeasure => MeasuredAt(budget: m_refusedThrough),
                    _ => AnyRevision,
                };

                // A fold or facing refusal stands while the triangles it read do (m_triangleRejected). Only the link test
                // reads the neighbour's fan; every other refusal reads the place's own fan, its samples and lines, and
                // the neighbour's fixed position, so it stands until the place's revision moves.
                if (m_keptByTriangles) {
                    m_triangleRejected.Set(key: PackedIntPair.Pack(high: place, low: target), value: new TriangleKeep(
                        Triangle: m_refusedTriangle,
                        Stamp: m_triangleStamps[m_refusedTriangle],
                        First: m_refusedFirst,
                        FirstStamp: ((m_refusedFirst < 0) ? 0 : m_triangleStamps[m_refusedFirst]),
                        Second: m_refusedSecond,
                        SecondStamp: ((m_refusedSecond < 0) ? 0 : m_triangleStamps[m_refusedSecond]),
                        Word: word
                    ));
                }
                else {
                    m_rejected.Set(key: PackedIntPair.Pack(high: place, low: target), value: PackedIntPair.Pack(high: m_revisions[place], low: word));
                }
                quiet &= (outcome != Outcome.RefusedLinks);
                through = ((outcome == Outcome.RefusedMeasure) ? Math.Min(val1: through, val2: m_refusedThrough) : through);
            }
            if (quiet) {
                m_quiet[place] = true;
                m_quietRevision[place] = m_revisions[place];
                m_quietThrough[place] = through;
            }

            return 0;
        }

        // Adds the samples this collapser listed and measured, its copies and its refusals to the process's work.
        public void CountSamples() {
            ProcessWork.Add(amount: m_listedSamples, kind: Listed);
            ProcessWork.Add(amount: m_measuredSamples, kind: Measured);
            ProcessWork.Add(amount: m_copies, kind: Copies);
            for (var at = 0; (at < Refusals.Length); at++) { ProcessWork.Add(amount: m_refusals[at], kind: Refusals[at]); }
        }
        // The kinds counting a try's refusal, indexed by the test that refused it (m_refusedBy).
        private static readonly WorkKind[] Refusals = [RefusedShape, RefusedFold, RefusedFacing, RefusedLinks, RefusedSamples, RefusedLines, RefusedStrays];
        private const int ByShape = 0, ByFold = 1, ByFacing = 2, ByLinks = 3, BySamples = 4, ByLines = 5, ByStrays = 6;
        // Records the test that refuses the try under way, for TryPlace to count, and returns the refusal.
        private Outcome RefusedBy(int test, Outcome outcome) {
            m_refusedBy = test;
            return outcome;
        }
        private ReadOnlySpan<(double Cost, int Place)> Prices(int place) {
            ref var run = ref m_priceRuns[place];
            if (!run.Ready) {
                Targets(place);
                var count = m_targetPlaces.Count;
                if (count > run.Capacity) {
                    run.Capacity = Math.Max(count, 2 * run.Capacity);
                    if (m_prices.Count == 0 || m_prices[^1].Capacity - m_prices[^1].Length < run.Capacity) {
                        var capacity = Math.Max(run.Capacity, Math.Min(4096, 3 * m_triangles));
                        m_prices.Add(m_scope.RentList<(double Cost, int Place)>(capacity));
                    }
                    run.Page = m_prices.Count - 1;
                    run.Start = m_prices[run.Page].Length;
                    _ = m_prices[run.Page].Extend(count: run.Capacity);
                }
                run.Count = count;
                run.Ready = true;
                if (count == 0) { return []; }
                var prices = m_prices[run.Page].GetSpan().Slice(run.Start, count);
                for (var index = 0; index < count; index++) {
                    var target = m_targetPlaces[index];
                    prices[index] = (Cost(place, target), target);
                }
                prices.Sort(comparer: default(ItemThenIndexOrder<double>));
            }
            return run.Count == 0 ? [] : m_prices[run.Page].GetSpan().Slice(run.Start, run.Count);
        }

        // Whether a kept refusal of the edge still stands, with the word it was kept by.
        private bool Refused(int from, int to, out long rejected) {
            var key = PackedIntPair.Pack(high: from, low: to);

            if (m_rejected.TryGetValue(key: key, value: out rejected) && (PackedIntPair.High(value: rejected) == m_revisions[from])) {
                var low = PackedIntPair.Low(value: rejected);

                // A measured refusal's word falls as its budget rises, so it stands while this level's budget is no higher.
                if ((low < AnyRevision) ? (MeasuredAt(budget: m_budget) >= low) : ((low == AnyRevision) || (low == m_revisions[to]))) { return true; }
            }

            // A copied refusal's word is the neighbour's revision, which keeps the place listed (TryPlace) as a link's does.
            if (m_copiedRejected.TryGetValue(key: key, value: out rejected) && (PackedIntPair.High(value: rejected) == m_revisions[from]) && (PackedIntPair.Low(value: rejected) == m_revisions[to])) { return true; }

            // A fold or facing refusal reads no neighbour's fan, and every change to the triangles it read moves the
            // place's revision, so it is worded as a shape or measured refusal of the place, which lets the place go quiet.
            if (!m_triangleRejected.TryGetValue(key: key, value: out var kept) || !Stands(from: from, kept: kept, to: to)) { return false; }
            rejected = PackedIntPair.Pack(high: m_revisions[from], low: kept.Word);
            return true;
        }
        // Whether a refusal its triangles decided would be refused again (TriangleKeep). Every triangle it read keeps
        // its stamp, so its corners and liveness are unchanged; a facing refusal's edge triangles are still the ones
        // TryCollapse would choose (the last of the place's fan, in its order, with the edge on each side), so the try
        // reaches the refusing triangle with the same vertices at the neighbour, or is refused before it; and the
        // level's budget is within the refusal's word.
        private bool Stands(int from, int to, in TriangleKeep kept) {
            if ((m_triangleStamps[kept.Triangle] != kept.Stamp) || ((kept.Word < AnyRevision) && (MeasuredAt(budget: m_budget) < kept.Word))) { return false; }
            if (kept.First < 0) { return true; }
            if ((m_triangleStamps[kept.First] != kept.FirstStamp) || (m_triangleStamps[kept.Second] != kept.SecondStamp)) { return false; }

            var (first, second) = (-1, -1);

            for (var at = m_fanStart[from]; (at < m_fanStart[(from + 1)]); at++) {
                var triangle = m_fan[at];

                if (!m_alive[triangle]) { continue; }

                var (_, next, after) = Around(place: from, triangle: triangle);

                if (next == to) { first = triangle; }
                if (after == to) { second = triangle; }
            }

            return ((first == kept.First) && (second == kept.Second));
        }
        // A refusal kept by the triangles it read (m_triangleRejected): the refusing triangle and its stamp, the collapsed
        // edge's two triangles and theirs (First -1 where only the refusing triangle was read), and the neighbour word
        // the refusal would carry in m_rejected (AnyRevision, or MeasuredAt the budget it stands through).
        private readonly record struct TriangleKeep(int Triangle, int Stamp, int First, int FirstStamp, int Second, int SecondStamp, int Word);
        // The neighbour word of a refusal the level's distance and normal budgets decided, standing through a budget:
        // below every other word.
        private static int MeasuredAt(int budget) => (AnyRevision - budget);

        // The neighbour revision a refusal that never read the neighbour's fan records; no revision is negative.
        private const int AnyRevision = -1;

        private enum Outcome : byte { Taken, Refused, RefusedLinks, RefusedMeasure, RefusedCopied }

        // A refusal after the place's vertices were mapped: one whose mapping read the neighbour's vertices (a corner's
        // other faces, CopyAt) depends on the neighbour's fan and the level's normal bound, so it is kept by the
        // neighbour's revision as well as the place's, through this level alone. Only a commit changes a fan's vertices,
        // and it stamps every place about the triangles it changes (Commit), the neighbour's among them.
        private Outcome Refusal(Outcome outcome) => ((m_otherCopies.Count > 0) ? Outcome.RefusedCopied : outcome);

        // Lists a place's alive triangles: the pass's list less those a collapse this pass removed.
        private List<int> Alive(int place, List<int> fan) {
            fan.Clear();
            for (var at = m_fanStart[place]; (at < m_fanStart[(place + 1)]); at++) {
                if (m_alive[m_fan[at]]) { fan.Add(item: m_fan[at]); }
            }

            return fan;
        }
        // Lists the places a place may collapse onto: any neighbour for a free place, those along its creases and material
        // edges for one that slides.
        private void Targets(int place) {
            m_targetPlaces.Clear();
            if (m_kind[place] == Slides) {
                // Kind ran on this fan when it last changed (Run, Pass), so its slide targets stand.
                var count = m_slideCounts[place];

                if (count < 0) {
                    _ = Kind(penalize: false, place: place);
                    m_targetPlaces.AddRange(collection: m_features);
                } else {
                    m_targetPlaces.AddRange(source: ((ReadOnlySpan<int>)m_slideTargets.GetSpan().Slice(start: (SlideTargets * place), length: count)));
                }

                return;
            }

            foreach (var triangle in Alive(fan: m_from, place: place)) {
                var (_, next, _) = Around(place: place, triangle: triangle);

                m_targetPlaces.Add(item: next);
            }
        }
        // Whether a triangle's three corners lie at three places.
        private bool Distinct(int triangle) {
            var a = m_cornerPlace[(3 * triangle)];
            var b = m_cornerPlace[((3 * triangle) + 1)];
            var c = m_cornerPlace[((3 * triangle) + 2)];

            return ((a != b) && (b != c) && (a != c));
        }
        // A triangle seen from one of its places: its corner there, then the places after it in winding order.
        private (int Corner, int Next, int After) Around(int place, int triangle) {
            var first = (3 * triangle);

            for (var corner = 0; (corner < 2); corner++) {
                if (m_cornerPlace[(first + corner)] == place) {
                    return ((first + corner), m_cornerPlace[(first + ((corner + 1) % 3))], m_cornerPlace[(first + ((corner + 2) % 3))]);
                }
            }

            return ((first + 2), m_cornerPlace[first], m_cornerPlace[(first + 1)]);
        }
        private int CornerAt(int place, int triangle) {
            var first = (3 * triangle);

            return ((m_cornerPlace[first] == place) ? first : ((m_cornerPlace[(first + 1)] == place) ? (first + 1) : (first + 2)));
        }
        private static int NextCorner(int corner) => (((corner % 3) == 2) ? (corner - 2) : (corner + 1));
        private static int PreviousCorner(int corner) => (((corner % 3) == 0) ? (corner + 2) : (corner - 1));
        // Lists each place's alive triangles, from where the last step stopped: each place's alive corners counted (step 1),
        // the counts summed into each place's start (step 2), and each alive triangle filled in at its places (step 3); step
        // 0 is a listing not yet begun. True once the fans are listed.
        private bool Fans(WorkBudget budget) {
            var done = 0;

            if (m_fansStep == 0) {
                while (m_fansAt < m_fanStart.Length) {
                    var count = Math.Min(m_fanStart.Length - m_fansAt, 8192);
                    m_fanStart.AsSpan(m_fansAt, count).Clear();
                    m_fansAt += count;
                    if (m_fansAt < m_fanStart.Length && budget.Spent) { return false; }
                }
                (m_fansStep, m_fansAt) = (1, 0);
            }
            if (m_fansStep == 1) {
                while (m_fansAt < m_triangles) {
                    if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                    var triangle = m_fansAt++;

                    if (!m_alive[triangle]) { continue; }

                    for (var corner = 0; (corner < 3); corner++) {
                        m_fanStart[(m_cornerPlace[((3 * triangle) + corner)] + 1)]++;
                    }
                }
                (m_fansStep, m_fansAt) = (2, 0);
            }
            if (m_fansStep == 2) {
                while (m_fansAt < m_places) {
                    if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                    var place = m_fansAt++;

                    m_fanStart[(place + 1)] += m_fanStart[place];
                    m_filled[place] = 0;
                }
                (m_fansStep, m_fansAt) = (3, 0);
            }
            while (m_fansAt < m_triangles) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var triangle = m_fansAt++;

                if (!m_alive[triangle]) { continue; }

                for (var corner = 0; (corner < 3); corner++) {
                    var place = m_cornerPlace[((3 * triangle) + corner)];

                    m_fan[(m_fanStart[place] + m_filled[place]++)] = triangle;
                }
            }
            (m_fansStep, m_fansAt) = (0, 0);

            return true;
        }
        // A place's kind (KindOf), and locked wherever it is a seam the clusters share while the seams are held: the one
        // door every kind passes, so no clustered run moves a seam.
        private byte Kind(int place, bool penalize) {
            var kind = KindOf(penalize: penalize, place: place);

            return ((m_seamsHeld && m_seam[place]) ? Locked : kind);
        }
        // Sorts a place into free (on at most one crease or material edge, which ends there), sliding along its creases
        // and material edges, or locked where its triangles do not close one ring of edges two triangles share; lists the
        // far places of those edges (m_features) and, with `penalize`, adds the planes along them to its quadric. Which
        // slide keeps every side's vertices is the collapse's to judge.
        private byte KindOf(int place, bool penalize) {
            var fan = Alive(fan: m_from, place: place);
            var count = fan.Count;
            var seams = m_seams;

            m_features.Clear();
            seams.Clear();
            if (count < 3) { return Locked; }
            if (m_fanCorner.Length < count) {
                m_fanCorner = new int[(2 * count)];
                m_fanNext = new int[(2 * count)];
                m_fanAfter = new int[(2 * count)];
                m_fanTwin = new int[(2 * count)];
            }
            for (var at = 0; (at < count); at++) {
                (m_fanCorner[at], m_fanNext[at], m_fanAfter[at]) = Around(place: place, triangle: fan[at]);
                m_fanEdges[m_fanNext[at]] = (-1, -1);
                m_fanEdges[m_fanAfter[at]] = (-1, -1);
            }
            // Each neighbour must have exactly one outgoing and one incoming edge. Index those edges once rather
            // than searching the complete fan for every edge, then searching it again to walk the ring.
            for (var at = 0; (at < count); at++) {
                ref var next = ref m_fanEdges[m_fanNext[at]];
                ref var after = ref m_fanEdges[m_fanAfter[at]];

                next.Outgoing = ((next.Outgoing == -1) ? at : -2);
                after.Incoming = ((after.Incoming == -1) ? at : -2);
            }

            for (var at = 0; (at < count); at++) {
                var next = m_fanNext[at];
                var edge = m_fanEdges[next];
                // Keep the original edge order, including the penalty prefix before a malformed edge refuses the
                // fan. Those quadrics also price a locked place as a collapse target.
                if ((edge.Outgoing < 0) || (edge.Incoming < 0)) { return Locked; }
                var incoming = edge.Incoming;

                m_fanTwin[at] = incoming;

                var corner = m_fanCorner[at];
                var twinCorner = m_fanCorner[incoming];
                var feature = ((m_corners[corner] != m_corners[twinCorner]) || (m_corners[NextCorner(corner: corner)] != m_corners[PreviousCorner(corner: twinCorner)]) || (m_materials[fan[at]] != m_materials[fan[incoming]]));

                if (!feature) { continue; }

                if (penalize) {
                    AddEdge(other: next, place: place, triangle: fan[at]);
                    AddEdge(other: next, place: place, triangle: fan[incoming]);
                }
                if (m_corners[corner] != m_corners[twinCorner]) {
                    seams.Add(item: next);
                } else {
                    m_features.Add(item: next);
                }
            }
            if (!OneRing(count: count)) { return Locked; }

            // A place with several vertices slides only along its creases (its seams, two or more about a ring): each side of
            // the collapsed edge keeps its own vertices, and any other vertex takes a neighbour's by normal (Map).
            var copies = 1;

            for (var at = 1; (at < count); at++) {
                if (m_corners[m_fanCorner[at]] != m_corners[m_fanCorner[0]]) {
                    copies++;
                    break;
                }
            }
            if (copies > 1) {
                m_features.Clear();
                m_features.AddRange(collection: seams);

                return Slide(place: place);
            }

            return ((m_features.Count <= 1) ? Free : Slide(place: place));
        }
        // Keeps a sliding place's targets (m_features) for Targets, which reads them until the place's fan next changes.
        private byte Slide(int place) {
            var count = m_features.Count;

            m_slideCounts[place] = ((count <= SlideTargets) ? count : -1);
            if (count <= SlideTargets) { CollectionsMarshal.AsSpan(list: m_features).CopyTo(destination: m_slideTargets.GetSpan().Slice(start: (SlideTargets * place), length: SlideTargets)); }

            return Slides;
        }
        // Whether Kind's bijection closes one ring rather than several disjoint rings. Follow the incoming twins;
        // reversing the old outgoing walk visits the same cycle, without searching the fan at every step.
        private bool OneRing(int count) {
            var at = 0;
            var steps = 0;

            do {
                at = m_fanTwin[at];
                steps++;
            } while ((at > 0) && (steps <= count));

            return ((at == 0) && (steps == count));
        }
        // Tries to collapse one place onto a neighbour, taking it only where the mesh stays a closed ring of untwisted
        // triangles about the neighbour and every sample of the triangles it changes stays within the bounds.
        private Outcome TryCollapse(int from, int to, double error, double cosine) {
            var fan = m_from;
            var first = -1;
            var second = -1;
            var firstAt = -1;
            var secondAt = -1;

            m_refusedBy = ByShape;
            m_keptByTriangles = false;
            for (var index = 0; (index < fan.Count); index++) {
                ref readonly var original = ref m_previous[index];

                if (original.Next == to) { (first, firstAt) = (fan[index], index); }
                if (original.After == to) { (second, secondAt) = (fan[index], index); }
            }
            if ((first < 0) || (second < 0)) { return Outcome.Refused; }

            var firstOpposite = m_previous[firstAt].After;
            var secondOpposite = m_previous[secondAt].Next;

            if (firstOpposite == secondOpposite) { return Outcome.Refused; }

            // Each side of the collapsed edge keeps its own vertices: a triangle about the place takes, at the neighbour,
            // the vertex the edge's triangle on its side has there.
            var fromFirst = m_corners[m_previous[firstAt].Corner];
            var toFirst = m_corners[CornerAt(place: to, triangle: first)];
            var fromSecond = m_corners[m_previous[secondAt].Corner];
            var toSecond = m_corners[CornerAt(place: to, triangle: second)];

            if ((fromFirst == fromSecond) && (toFirst != toSecond)) { return Outcome.Refused; }

            var (tx, ty, tz) = (m_point[to].X, m_point[to].Y, m_point[to].Z);

            m_fromFirst = fromFirst;
            m_toFirst = toFirst;
            m_fromSecond = fromSecond;
            m_toSecond = toSecond;
            m_otherCopies.Clear();
            m_making.Clear();
            for (var index = 0; (index < fan.Count); index++) {
                if ((index == firstAt) || (index == secondAt)) { continue; }

                ref readonly var original = ref m_previous[index];
                var triangle = original.Surface.Triangle;
                var corner = original.Corner;
                var vertex = m_corners[corner];
                ref readonly var old = ref original.Surface;

                var (ax, ay, az, bx, by, bz, cx, cy, cz) = (old.Ax, old.Ay, old.Az, old.Bx, old.By, old.Bz, old.Ex, old.Ey, old.Ez);
                var oldLongest = original.Longest;
                var (ox, oy, oz) = original.Face;
                var moved = (corner - (3 * triangle));

                if (moved == 0) { (ax, ay, az) = (tx, ty, tz); } else if (moved == 1) { (bx, by, bz) = (tx, ty, tz); } else { (cx, cy, cz) = (tx, ty, tz); }

                var newLongest = LongestSquared(ax: ax, ay: ay, az: az, bx: bx, by: by, bz: bz, cx: cx, cy: cy, cz: cz);
                var (nx, ny, nz) = Cross(ax: ax, ay: ay, az: az, bx: bx, by: by, bz: bz, cx: cx, cy: cy, cz: cz);
                var oldLength = original.Length;
                var newLength = Math.Sqrt(d: (((nx * nx) + (ny * ny)) + (nz * nz)));

                if (!(newLength > (1e-12 * oldLength)) ||
                    ((oldLength >= (0.05 * oldLongest)) && (newLength < (0.05 * newLongest))) ||
                    ((((ox * nx) + (oy * ny)) + (oz * nz)) < ((FlipCosine * oldLength) * newLength))) {
                    // The fold reads this triangle alone. It is kept by the triangle's stamp unless the triangle also has
                    // the collapsed edge (a non-manifold edge), where another commit could make it the edge's triangle,
                    // which the try passes over.
                    (m_refusedTriangle, m_refusedFirst, m_refusedSecond) = (triangle, -1, -1);
                    m_keptByTriangles = ((original.Next != to) && (original.After != to));
                    return RefusedBy(outcome: Outcome.Refused, test: ByFold);
                }
                // The copy is chosen after the fold test, which reads no copy, so a folding triangle walks no neighbour's fan.
                if ((vertex != fromFirst) && (vertex != fromSecond) && (OtherCopy(vertex: vertex) < 0)) {
                    m_otherCopies.Add(item: (vertex, CopyAt(cosine: cosine, place: to, vertex: vertex)));
                }

                // The face keeps the side of its vertices' normals it had, or the opaque pass, which culls back faces,
                // would leave a hole where the shading faces the camera, and does not roll into a curved-surface sliver
                // whose geometric face normal parts from its corners' shading normals.
                var after = Vector3.Zero;

                for (var other = (3 * triangle); (other < ((3 * triangle) + 3)); other++) {
                    after += Normal(vertex: ((other == corner) ? Map(vertex: vertex) : m_corners[other]));
                }

                var dotBefore = original.DotBefore;
                var dotAfter = (((nx * after.X) + (ny * after.Y)) + (nz * after.Z));
                // The facing test reads this triangle and, through Map, the vertex its moved corner takes at the
                // neighbour: on either side of the edge, the edge's triangles' (kept by the three triangles' stamps), or
                // else a copy CopyAt chose from the neighbour's fan at the level's normal bound (kept as a copied refusal).
                var copied = ((vertex != fromFirst) && (vertex != fromSecond));

                (m_refusedTriangle, m_refusedFirst, m_refusedSecond) = (triangle, first, second);
                m_keptByTriangles = !copied;
                if ((dotBefore > 0.0) != (dotAfter > 0.0)) { return RefusedBy(outcome: (copied ? Outcome.RefusedCopied : Outcome.Refused), test: ByFacing); }
                if (dotBefore > 0.0) {
                    var beforeLen = original.NormalSumLength;
                    var afterLen = after.Length();

                    if ((beforeLen > 1e-12) && (afterLen > 1e-12)) {
                        var alignBefore = original.AlignBefore;
                        var alignAfter = (dotAfter / (newLength * afterLen));

                        // The floor follows the level's normal bound, so the refusal stands only through the levels whose
                        // floor still refuses this triangle.
                        if (alignAfter < AlignFloor(before: alignBefore, cosine: cosine)) {
                            m_refusedThrough = AlignedLevel(align: alignAfter, before: alignBefore);
                            return RefusedBy(outcome: (copied ? Outcome.RefusedCopied : Outcome.RefusedMeasure), test: ByFacing);
                        }
                    }
                }
                m_keptByTriangles = false;
            }
            // The link test walks the neighbour's fan, so it follows the turn and facing tests over the place's own fan,
            // which refuse most collapses; its refusal reads no other copy, so it is kept by the neighbour's revision.
            if (!Links(firstOpposite: firstOpposite, from: from, secondOpposite: secondOpposite, to: to)) { return RefusedBy(outcome: Outcome.RefusedLinks, test: ByLinks); }

            // Each measure that refuses names the budget its refusal stands through (m_refusedThrough).
            if (!Measure(cosine: cosine, error: error, fan: fan, first: first, from: from, fromFirst: fromFirst, second: second, to: to, toFirst: toFirst, toSecond: toSecond)) { return RefusedBy(outcome: Refusal(outcome: Outcome.RefusedMeasure), test: BySamples); }
            // The line check is the cheaper of the two, and neither changes what the other measures.
            if (!MeasureLines(error: Math.Min(val1: error, val2: m_lineLimit), from: from, to: to)) { return RefusedBy(outcome: Refusal(outcome: Outcome.RefusedMeasure), test: ByLines); }
            if (!MeasureReverse(error: error, fan: fan)) { return RefusedBy(outcome: Refusal(outcome: Outcome.RefusedMeasure), test: ByStrays); }

            // The taken collapse's triangles, which CommitTaken commits.
            m_first = first;
            m_second = second;

            return Outcome.Taken;
        }
        // The least alignment a triangle about a collapse keeps between its face and its corners' normal sum: the level's
        // normal bound, held to at most fifteen degrees' cosine, and never more than a hundredth below its alignment before.
        private static double AlignFloor(double cosine, double before) => Math.Min(val1: Math.Min(val1: 0.9659, val2: cosine), val2: (before - 0.01));
        // The budget an alignment refusal stands through (NeededLevel's contract): the first later level whose floor
        // `align` meets, or the chain's last budget where none does.
        private int AlignedLevel(double align, double before) {
            for (var level = m_budget; (level < m_cosines.Length); level++) {
                if (align >= AlignFloor(before: before, cosine: m_cosines[level])) { return level; }
            }
            return m_cosines.Length;
        }
        // Commits the collapse TryCollapse took last, of a place onto a neighbour.
        private void CommitTaken(int from, int to) => Commit(fan: m_from, first: m_first, from: from, fromFirst: m_fromFirst, second: m_second, to: to, toFirst: m_toFirst, toSecond: m_toSecond);
        // The first place at or past `after + 1` in a span that holds a value, or -1.
        private static int NextIndex(ReadOnlySpan<int> span, int value, int after) {
            var rest = span[(after + 1)..].IndexOf(value: value);

            return ((rest < 0) ? -1 : (after + 1 + rest));
        }
        // Failed neighbours leave the source fan unchanged. Lay its old geometry out once for all their forward and
        // reverse checks; Pass stops trying neighbours immediately after the first commit changes it.
        private void PrepareFrom(int place) {
            var fan = Alive(fan: m_from, place: place);

            m_reverseEdges.Clear();
            // The source fan's lines and tracked samples are the same for every neighbour tried, so the first that needs
            // them lists them.
            m_linesListed = false;
            m_sourcesListed = 0;
            m_sources.Clear();
            m_deferred.Clear();
            m_source = place;

            if (m_measured.Length < fan.Count) {
                m_measured = new Candidate[(2 * fan.Count)];
                m_previous = new OriginalTriangle[(2 * fan.Count)];
                m_laid = new int[(2 * fan.Count)];
            }
            // Every neighbour's link test reads the place's neighbours.
            m_neighbours.Clear();
            for (var index = 0; (index < fan.Count); index++) {
                var triangle = fan[index];

                var (corner, next, after) = Around(place: place, triangle: triangle);
                var (ax, ay, az, bx, by, bz, ex, ey, ez) = Positions(triangle: triangle);
                var face = Cross(ax: ax, ay: ay, az: az, bx: bx, by: by, bz: bz, cx: ex, cy: ey, cz: ez);
                var sum = Vector3.Zero;

                m_neighbours.Add(item: next);
                m_neighbours.Add(item: after);
                for (var at = (3 * triangle); (at < ((3 * triangle) + 3)); at++) { sum += Normal(vertex: m_corners[at]); }

                var length = Math.Sqrt(d: (((face.Item1 * face.Item1) + (face.Item2 * face.Item2)) + (face.Item3 * face.Item3)));
                var dotBefore = (((face.Item1 * sum.X) + (face.Item2 * sum.Y)) + (face.Item3 * sum.Z));
                var sumLength = sum.Length();

                m_previous[index] = new OriginalTriangle {
                    Surface = new Candidate { Ax = ax, Ay = ay, Az = az, Bx = bx, By = by, Bz = bz, Ex = ex, Ey = ey, Ez = ez, Material = m_materials[triangle], Triangle = triangle },
                    Face = face,
                    Length = length,
                    Longest = LongestSquared(ax: ax, ay: ay, az: az, bx: bx, by: by, bz: bz, cx: ex, cy: ey, cz: ez),
                    DotBefore = dotBefore,
                    NormalSumLength = sumLength,
                    AlignBefore = (dotBefore / (length * sumLength)),
                    Corner = corner,
                    Next = next,
                    After = after,
                };
                Bounds(candidate: ref m_previous[index].Surface);
            }
        }
        // Lists the next phase of the samples tracked to the prepared fan's triangles for Measure: the removed vertex's,
        // then every other. Most refusals are decided by the removed vertex's own samples, so the rest are listed only
        // once a measure has passed all of those, in the order a whole listing gives.
        private void ListSources() {
            if (m_sourcesListed++ > 0) {
                foreach (var (sample, index, vertex, at) in m_deferred) { AddSource(at: at, index: index, sample: sample, vertex: vertex); }
                return;
            }

            var fan = m_from;
            var place = m_source;

            for (var index = 0; (index < fan.Count); index++) {
                for (var sample = m_tracked[fan[index]]; (sample >= 0); sample = m_sampleNext[sample]) {
                    var vertex = m_sampleVertex[sample];
                    var at = m_placeOf[vertex];

                    if (at == place) {
                        AddSource(at: at, index: index, sample: sample, vertex: vertex);
                    } else {
                        m_deferred.Add(item: (sample, index, vertex, at));
                    }
                }
            }
        }
        private void AddSource(int sample, int index, int vertex, int at) {
            var own = m_normals[vertex];

            m_listedSamples++;
            m_sources.Add(item: new Source {
                Sample = sample,
                Index = index,
                Vertex = vertex,
                Px = m_point[at].X,
                Py = m_point[at].Y,
                Pz = m_point[at].Z,
                Own = own,
                OwnLength = Math.Sqrt(d: (((own.X * ((double)own.X)) + (own.Y * ((double)own.Y))) + (own.Z * ((double)own.Z)))),
                Material = m_sampleMaterial[sample],
                Feature = (m_waivesNormals ? m_feature[at] : double.PositiveInfinity),
            });
        }

        // A source fan triangle as it stands: its geometry, face normal and its length, its longest edge squared, its face
        // normal's dot with its corners' normal sum, that sum's length and their alignment (the dot over both lengths), and
        // the collapsing place's corner in it with the places after that corner in winding order. Every neighbour TryCollapse
        // tries reads them unchanged, so PrepareFrom computes them once a source fan.
        private struct OriginalTriangle {
            public Candidate Surface;
            public (double X, double Y, double Z) Face;
            public double Length, Longest, DotBefore, AlignBefore;
            public float NormalSumLength;
            public int Corner, Next, After;
        }
        // The square of a triangle's longest edge.
        private static double LongestSquared(double ax, double ay, double az, double bx, double by, double bz, double cx, double cy, double cz) => Math.Max(
            val1: ((((bx - ax) * (bx - ax)) + ((by - ay) * (by - ay))) + ((bz - az) * (bz - az))),
            val2: Math.Max(
                val1: ((((cx - bx) * (cx - bx)) + ((cy - by) * (cy - by))) + ((cz - bz) * (cz - bz))),
                val2: ((((ax - cx) * (ax - cx)) + ((ay - cy) * (ay - cy))) + ((az - cz) * (az - cz)))
            )
        );

        // Bounds how far each triangle Measure laid out strays from the mesh's own surface: its centroid's and its edge
        // midpoints' distance to the nearest triangle of its material about the collapsing place as it stands, plus that
        // triangle's own bound. A surface sample is measured to the nearest triangle alone, so a triangle no sample needs
        // (one cutting through a thin rod, its corners on opposite sides) is measured here. False when one strays past the
        // bound.
        private bool MeasureReverse(List<int> fan, double error) {
            m_strays.Clear();
            for (var at = 0; (at < m_laidCount); at++) {
                ref readonly var candidate = ref m_measured[at];
                var bound = 0.0;

                // Shared edges establish the maximum first. The centroid often needs only one witness below it.
                for (var order = 0; (order < 4); order++) {
                    var point = ((order + 1) % 4);

                    var (px, py, pz) = point switch {
                        0 => (candidate.Cx, candidate.Cy, candidate.Cz),
                        1 => ((0.5 * (candidate.Ax + candidate.Bx)), (0.5 * (candidate.Ay + candidate.By)), (0.5 * (candidate.Az + candidate.Bz))),
                        2 => ((0.5 * (candidate.Bx + candidate.Ex)), (0.5 * (candidate.By + candidate.Ey)), (0.5 * (candidate.Bz + candidate.Ez))),
                        _ => ((0.5 * (candidate.Ex + candidate.Ax)), (0.5 * (candidate.Ey + candidate.Ay)), (0.5 * (candidate.Ez + candidate.Az))),
                    };
                    var nearest = double.PositiveInfinity;
                    var edge = point switch {
                        1 => PackedIntPair.PackUnordered(a: candidate.Pa, b: candidate.Pb),
                        2 => PackedIntPair.PackUnordered(a: candidate.Pb, b: candidate.Pc),
                        _ => PackedIntPair.PackUnordered(a: candidate.Pc, b: candidate.Pa),
                    };
                    var key = (edge, candidate.Material);
                    var next = 0;

                    if ((point != 0) && m_reverseEdges.TryGetValue(key: key, value: out var cached)) {
                        nearest = cached.Distance;
                        next = cached.Next;
                    }

                    // An upper witness no greater than the maximum already measured cannot change that maximum.
                    // Otherwise finish the exact nearest search, resuming in the same order after any cached prefix.
                    for (var oldAt = next; ((nearest > bound) && (oldAt < fan.Count)); oldAt++) {
                        next = (oldAt + 1);
                        ref readonly var old = ref m_previous[oldAt].Surface;

                        if (old.Material != candidate.Material) { continue; }
                        var stray = m_stray[old.Triangle];

                        if (Beyond(candidate: in old, distance: (nearest - stray), px: px, py: py, pz: pz)) { continue; }

                        var (ax, ay, az, bx, by, bz, cx, cy, cz) = (old.Ax, old.Ay, old.Az, old.Bx, old.By, old.Bz, old.Ex, old.Ey, old.Ez);
                        var (u, v, w) = Closest(ax: ax, ay: ay, az: az, bx: bx, by: by, bz: bz, cx: cx, cy: cy, cz: cz, px: px, py: py, pz: pz);
                        var (dx, dy, dz) = (((((u * ax) + (v * bx)) + (w * cx)) - px), ((((u * ay) + (v * by)) + (w * cy)) - py), ((((u * az) + (v * bz)) + (w * cz)) - pz));

                        nearest = Math.Min(val1: nearest, val2: (Math.Sqrt(d: (((dx * dx) + (dy * dy)) + (dz * dz))) + stray));
                    }

                    if (point != 0) { m_reverseEdges[key] = (nearest, next); }
                    bound = Math.Max(val1: bound, val2: nearest);
                    // The bound only grows. A later point cannot rescue a refused triangle. A point that refuses ran its
                    // search to the end, since each witness it met lay past the bound, so its nearest is exact.
                    if (!(bound <= error)) {
                        m_refusedThrough = NeededLevel(distance: nearest, limit: double.PositiveInfinity);
                        return false;
                    }
                }

                m_strays.Add(item: bound);
            }

            return true;
        }
        // Lists the far places of a place's crease and material edges: the edges whose two triangles keep different
        // vertices at either end or carry different materials. The place's triangles close one ring of edges two
        // triangles share wherever it can move, so each edge has its twin.
        private void Lines(int place, List<int> fan, List<int> into) {
            var count = fan.Count;

            into.Clear();
            if (m_ringCorner.Length < count) {
                m_ringCorner = new int[(2 * count)];
                m_ringNext = new int[(2 * count)];
                m_ringAfter = new int[(2 * count)];
            }
            for (var at = 0; (at < count); at++) {
                (m_ringCorner[at], m_ringNext[at], m_ringAfter[at]) = Around(place: place, triangle: fan[at]);
            }
            // Each edge's twins are the fan's triangles whose place after the corner is the edge's far place, in fan
            // order: one on a manifold edge, every one on a non-manifold edge. A fan is a few triangles, so the search
            // reads only the fan, never a table as long as the mesh's places.
            var afters = m_ringAfter.AsSpan(start: 0, length: count);

            for (var at = 0; (at < count); at++) {
                var next = m_ringNext[at];

                for (var twin = afters.IndexOf(value: next); (twin >= 0); twin = NextIndex(span: afters, value: next, after: twin)) {
                    Line(at: at, fan: fan, into: into, twin: twin);
                }
            }
        }
        private void Line(int at, int twin, List<int> fan, List<int> into) {
            var (corner, twinCorner) = (m_ringCorner[at], m_ringCorner[twin]);

            if ((m_corners[corner] != m_corners[twinCorner]) || (m_corners[NextCorner(corner: corner)] != m_corners[PreviousCorner(corner: twinCorner)]) || (m_materials[fan[at]] != m_materials[fan[twin]])) {
                into.Add(item: m_ringNext[at]);
            }
        }
        private void AddLine(int a, int b, double x, double y, double z) {
            var sample = m_lineX.Length;

            m_lineNext.Add(item: -1);
            AppendLine(a: a, b: b, sample: sample);
            m_lineX.Add(item: x);
            m_lineY.Add(item: y);
            m_lineZ.Add(item: z);
            m_lineDistance.Add(item: 0.0);
        }
        // A sample belongs to one edge. Relink it in append order, retaining the measurement and tie order without
        // allocating and copying a new per-edge sample list whenever a collapse moves the edge.
        private void AppendLine(int a, int b, int sample) {
            var key = PackedIntPair.PackUnordered(a: a, b: b);
            var first = sample;

            if (m_lines.TryGetValue(key: key, value: out var samples)) {
                first = samples.First;
                m_lineNext[samples.Last] = sample;
            }
            m_lineNext[sample] = -1;
            m_lines.Set(key, (first, sample));
        }
        // Measures every line sample on an edge the collapsing place's lines (PrepareFrom's m_lineNeighbours) leave against
        // the edges they become, from the neighbour to each of the place's other line places, choosing the nearest within
        // the bound; false when one has none.
        private bool MeasureLines(int from, int to, double error) {
            m_lineChoices.Clear();
            if (!m_linesListed) {
                Lines(fan: m_from, into: m_lineNeighbours, place: from);
                m_linesListed = true;
            }
            foreach (var line in m_lineNeighbours) {
                if (!m_lines.TryGetValue(key: PackedIntPair.PackUnordered(a: from, b: line), value: out var samples)) { continue; }

                for (var sample = samples.First; (sample >= 0); sample = m_lineNext[sample]) {
                    var bestOther = -1;
                    var bestDistance = double.PositiveInfinity;

                    foreach (var other in m_lineNeighbours) {
                        if (other == to) { continue; }

                        var distance = Segment(a: to, b: other, sample: sample);

                        if (distance < bestDistance) {
                            bestOther = other;
                            bestDistance = distance;
                        }
                    }
                    if (!(bestDistance <= error)) {
                        m_refusedThrough = NeededLevel(distance: bestDistance, limit: m_lineLimit);
                        return false;
                    }

                    m_lineChoices.Add(item: (sample, bestOther, bestDistance));
                }
            }

            return true;
        }
        // Moves the measured line samples onto the edges they now lie on.
        private void CommitLines(int from, int to) {
            foreach (var line in m_lineNeighbours) {
                _ = m_lines.Remove(key: PackedIntPair.PackUnordered(a: from, b: line));
            }
            foreach (var (sample, other, distance) in m_lineChoices) {
                AppendLine(a: to, b: other, sample: sample);
                m_lineDistance[sample] = distance;
            }
        }
        // A line sample's distance to the segment between two places.
        private double Segment(int a, int b, int sample) {
            var (ax, ay, az) = (m_point[a].X, m_point[a].Y, m_point[a].Z);
            var (ex, ey, ez) = ((m_point[b].X - ax), (m_point[b].Y - ay), (m_point[b].Z - az));
            var (px, py, pz) = ((m_lineX[sample] - ax), (m_lineY[sample] - ay), (m_lineZ[sample] - az));
            var length = (((ex * ex) + (ey * ey)) + (ez * ez));
            var along = ((length > 0.0) ? Math.Clamp(max: 1.0, min: 0.0, value: ((((px * ex) + (py * ey)) + (pz * ez)) / length)) : 0.0);

            var (dx, dy, dz) = ((px - (along * ex)), (py - (along * ey)), (pz - (along * ez)));

            return Math.Sqrt(d: (((dx * dx) + (dy * dy)) + (dz * dz)));
        }
        // Whether the two places share no neighbour but the edge's two opposite places, so the collapse pinches nothing.
        private bool Links(int from, int to, int firstOpposite, int secondOpposite) {
            var neighbours = CollectionsMarshal.AsSpan(list: m_neighbours);

            foreach (var triangle in Alive(fan: m_to, place: to)) {
                var (_, next, after) = Around(place: to, triangle: triangle);

                if ((next != from) && (next != firstOpposite) && (next != secondOpposite) && neighbours.Contains(value: next)) { return false; }
                if ((after != from) && (after != firstOpposite) && (after != secondOpposite) && neighbours.Contains(value: after)) { return false; }
            }

            return true;
        }
        // The vertex a triangle about the collapsing place takes at the neighbour: the one on its side of the collapsed edge,
        // or for a vertex on neither side, the one TryCollapse chose for it (CopyAt). The one door every remapped corner,
        // laid-out triangle and facing check reads.
        private int Map(int vertex) {
            if (vertex == m_fromFirst) { return m_toFirst; }
            if (vertex == m_fromSecond) { return m_toSecond; }

            var copy = OtherCopy(vertex: vertex);

            return ((copy < 0) ? m_toSecond : copy);
        }
        private int OtherCopy(int vertex) {
            foreach (var (from, to) in m_otherCopies) {
                if (from == vertex) { return to; }
            }
            return -1;
        }
        // The neighbour's vertex a corner's third face takes: the one at the place whose normal lies nearest the vertex's
        // within the level's angle, or else a vertex made at the place with the vertex's own normal, which Commit keeps
        // (m_making). Either way the face's shading there turns by no more than the level allows before Measure checks it.
        private int CopyAt(int place, int vertex, double cosine) {
            var own = Normal(vertex: vertex);
            var ownLength = own.Length();
            var best = -1;
            var bestCosine = cosine;

            m_copies++;
            foreach (var triangle in Alive(fan: m_to, place: place)) {
                var copy = m_corners[CornerAt(place: place, triangle: triangle)];
                var normal = Normal(vertex: copy);
                var length = (((double)ownLength) * normal.Length());
                var cos = ((length > 0.0) ? (Vector3.Dot(vector1: own, vector2: normal) / length) : -1.0);

                if (cos >= bestCosine) {
                    best = copy;
                    bestCosine = cos;
                }
            }
            if (best >= 0) { return best; }
            m_making.Add(item: own);
            return ((m_ownVertices + m_madeVertices.Count + m_making.Count) - 1);
        }
        // A vertex's normal: one of the mesh's own, one a collapse made, or one the collapse being measured would make.
        private Vector3 Normal(int vertex) {
            if (vertex < m_ownVertices) { return m_normals[vertex]; }

            var made = (vertex - m_ownVertices);

            return ((made < m_madeVertices.Count) ? m_madeVertices[made].Normal : m_making[(made - m_madeVertices.Count)]);
        }
        // Measures every sample tracked to a triangle about the collapsing place against the triangles that stay, as they
        // will be, choosing for each the nearest of its material within the bounds; false when one has none.
        private bool Measure(List<int> fan, int from, int to, int first, int second, int fromFirst, int toFirst, int toSecond, double error, double cosine) {
            m_samples.Clear();
            m_choices.Clear();

            var candidates = Lay(fan: fan, first: first, from: from, fromFirst: fromFirst, second: second, to: to, toFirst: toFirst, toSecond: toSecond);

            m_laidCount = candidates;
            // The removed vertex is often the first sample that refuses a target, so its samples are listed and measured
            // first, then all remaining samples; each still chooses its exact nearest admissible witness independently of
            // the others.
            for (var next = 0; ; next++) {
                while ((next == m_sources.Count) && (m_sourcesListed < 2)) { ListSources(); }
                if (next >= m_sources.Count) { break; }

                ref readonly var source = ref CollectionsMarshal.AsSpan(list: m_sources)[next];

                m_measuredSamples++;
                // A sample's own triangle, where it stays, is measured first: it is most often the nearest, and the
                // others then fall to the bound on the nearest yet.
                var laid = m_laid[source.Index];

                // An original vertex retained by its tracked triangle has exactly its original position, normal and
                // material. Its own corner is a zero-distance witness without a nearest search.
                if ((laid >= 0) && (source.Own != Vector3.Zero)) {
                    ref readonly var retained = ref m_measured[laid];

                    if ((source.Vertex == retained.Va) || (source.Vertex == retained.Vb) || (source.Vertex == retained.Vc)) {
                        m_samples.Add(item: source.Sample);
                        m_choices.Add(item: (retained.Triangle, 0.0));
                        continue;
                    }
                }

                var best = -1;
                var bestDistance = double.PositiveInfinity;
                var bestCosine = -1.0;

                if (laid >= 0) {
                    Offer(at: laid, best: ref best, bestCosine: ref bestCosine, bestDistance: ref bestDistance, cosine: cosine, error: error, source: in source);
                }
                for (var at = 0; (at < candidates); at++) {
                    if (at != laid) {
                        Offer(at: at, best: ref best, bestCosine: ref bestCosine, bestDistance: ref bestDistance, cosine: cosine, error: error, source: in source);
                    }
                }
                if (best < 0) {
                    m_refusedThrough = NeededLevel(candidates: candidates, source: in source);
                    return false;
                }

                m_samples.Add(item: source.Sample);
                m_choices.Add(item: (m_measured[best].Triangle, bestDistance));
            }

            return true;
        }

        // The budget a refusal stands through: the first later level whose bounds a refused measure's exact answer meets, so
        // every level before it refuses the collapse on that witness alone, whatever the others measure; the chain's last
        // budget where none does. Every input a measure reads is the place's own fan, its samples and lines and the
        // neighbour's fixed position, which the refusal's place revision guards; only the level's bounds vary, and they
        // loosen level by level. A level's budget is its index plus one, so a refusal standing through budget k stands at
        // every level before level k.
        private int NeededLevel(double distance, double limit, double cosine = 1.0, double feature = double.PositiveInfinity) {
            for (var level = m_budget; (level < m_errors.Length); level++) {
                if ((distance <= Math.Min(val1: m_errors[level], val2: limit)) && Shades(cosine: cosine, error: m_errors[level], feature: feature, least: m_cosines[level])) { return level; }
            }
            return m_errors.Length;
        }
        // Whether a sample's normal meets a level's bound: within its angle, or waived where the sample lies nearer a sharp
        // turn of the surface than the level's error (FeatureDistances).
        private static bool Shades(double cosine, double least, double feature, double error) => ((cosine >= least) || (feature < error));
        // NeededLevel of a surface sample no laid-out triangle took: the earliest level any triangle of its material meets,
        // each measured to the whole triangle (Offer's test with no bound to stop at).
        private int NeededLevel(int candidates, in Source source) {
            var needed = m_errors.Length;

            for (var at = 0; ((at < candidates) && (needed > m_budget)); at++) {
                ref readonly var candidate = ref m_measured[at];

                if (candidate.Material != source.Material) { continue; }

                var (distance, cos) = Nearest(candidate: in candidate, limit: double.PositiveInfinity, own: source.Own, ownLength: source.OwnLength, px: source.Px, py: source.Py, pz: source.Pz);

                needed = Math.Min(val1: needed, val2: NeededLevel(cosine: cos, distance: distance, feature: source.Feature, limit: double.PositiveInfinity));
            }
            return needed;
        }
        // A sample tracked to a triangle of the source fan, laid out for Measure: the fan index of its triangle, its vertex
        // and place's position, its normal and that normal's length, its material, and its place's distance along the mesh
        // to a sharp turn (infinite where no level waives a normal).
        private struct Source {
            public int Sample, Index, Vertex;
            public double Px, Py, Pz, OwnLength, Feature;
            public Vector3 Own;
            public uint Material;
        }

        // Measures a sample against one laid-out triangle of its material, keeping it where it is the nearest within the
        // bounds yet. A triangle wholly beyond the bound, or farther than the nearest yet, is not measured.
        private void Offer(int at, in Source source, double error, double cosine, ref int best, ref double bestDistance, ref double bestCosine) {
            ref readonly var candidate = ref m_measured[at];

            if (candidate.Material != source.Material) { return; }

            var (px, py, pz) = (source.Px, source.Py, source.Pz);

            if (Beyond(candidate: in candidate, px: px, py: py, pz: pz, distance: Math.Min(val1: error, val2: bestDistance))) { return; }

            var (sx, sy, sz) = ((px - candidate.Cx), (py - candidate.Cy), (pz - candidate.Cz));
            var reach = (Math.Sqrt(d: (((sx * sx) + (sy * sy)) + (sz * sz))) - candidate.Radius);

            if ((reach > error) || (reach > bestDistance)) { return; }

            var (distance, cos) = Nearest(candidate: in candidate, limit: Math.Min(val1: error, val2: bestDistance), own: source.Own, ownLength: source.OwnLength, px: px, py: py, pz: pz);

            if ((distance <= error) && Shades(cosine: cos, error: error, feature: source.Feature, least: cosine) && ((distance < bestDistance) || ((distance == bestDistance) && (cos > bestCosine)))) {
                best = at;
                bestDistance = distance;
                bestCosine = cos;
            }
        }
        // Lays out the triangles that stay about the collapsing place as they will be, once for every sample measured
        // against them, and returns their count.
        private int Lay(List<int> fan, int from, int to, int first, int second, int fromFirst, int toFirst, int toSecond) {
            var count = 0;

            for (var index = 0; (index < fan.Count); index++) {
                var triangle = fan[index];

                m_laid[index] = (((triangle == first) || (triangle == second)) ? -1 : count);
                if (m_laid[index] < 0) { continue; }

                var corner = (3 * triangle);

                var (a, b, c) = (m_corners[corner], m_corners[(corner + 1)], m_corners[(corner + 2)]);
                var (pa, pb, pc) = (m_cornerPlace[corner], m_cornerPlace[(corner + 1)], m_cornerPlace[(corner + 2)]);

                // A mapped vertex is the neighbour's, at its place.
                if (pa == from) { (a, pa) = (Map(vertex: a), to); }
                if (pb == from) { (b, pb) = (Map(vertex: b), to); }
                if (pc == from) { (c, pc) = (Map(vertex: c), to); }

                var (cx, cy, cz) = ((((m_point[pa].X + m_point[pb].X) + m_point[pc].X) / 3.0), (((m_point[pa].Y + m_point[pb].Y) + m_point[pc].Y) / 3.0), (((m_point[pa].Z + m_point[pb].Z) + m_point[pc].Z) / 3.0));
                var radius = 0.0;
                // The square root is monotonic and correctly rounded, so the root of the largest square is the largest root.

                foreach (var p in ((ReadOnlySpan<int>)[pa, pb, pc])) {
                    var (dx, dy, dz) = ((m_point[p].X - cx), (m_point[p].Y - cy), (m_point[p].Z - cz));

                    radius = Math.Max(val1: radius, val2: (((dx * dx) + (dy * dy)) + (dz * dz)));
                }
                radius = Math.Sqrt(d: radius);

                m_measured[count++] = new Candidate {
                    Ax = m_point[pa].X,
                    Ay = m_point[pa].Y,
                    Az = m_point[pa].Z,
                    Bx = m_point[pb].X,
                    By = m_point[pb].Y,
                    Bz = m_point[pb].Z,
                    Ex = m_point[pc].X,
                    Ey = m_point[pc].Y,
                    Ez = m_point[pc].Z,
                    Cx = cx,
                    Cy = cy,
                    Cz = cz,
                    Radius = (radius * (1.0 + 1e-9)),
                    Pa = pa,
                    Pb = pb,
                    Pc = pc,
                    Va = a,
                    Vb = b,
                    Vc = c,
                    Na = Normal(vertex: a),
                    Nb = Normal(vertex: b),
                    Nc = Normal(vertex: c),
                    Material = m_materials[triangle],
                    Triangle = triangle,
                };
                Bounds(candidate: ref m_measured[(count - 1)]);
            }

            return count;
        }
        // A box distance is a lower bound only. Leave a double-rounding margin and still use the exact measurement for
        // every candidate that can improve it; the three refusal checks and their recorded distances stay unchanged.
        private static bool Beyond(in Candidate candidate, double px, double py, double pz, double distance) {
            var dx = Math.Max(val1: 0.0, val2: Math.Max(val1: (candidate.LowX - px), val2: (px - candidate.HighX)));
            var dy = Math.Max(val1: 0.0, val2: Math.Max(val1: (candidate.LowY - py), val2: (py - candidate.HighY)));
            var dz = Math.Max(val1: 0.0, val2: Math.Max(val1: (candidate.LowZ - pz), val2: (pz - candidate.HighZ)));
            var margin = (1e-12 * (((1.0 + Math.Abs(value: px)) + Math.Abs(value: py)) + Math.Abs(value: pz)));
            var reach = (Math.Max(val1: 0.0, val2: distance) + margin);

            return ((((dx * dx) + (dy * dy)) + (dz * dz)) > (reach * reach));
        }
        private static void Bounds(ref Candidate candidate) {
            candidate.LowX = Math.Min(val1: candidate.Ax, val2: Math.Min(val1: candidate.Bx, val2: candidate.Ex));
            candidate.LowY = Math.Min(val1: candidate.Ay, val2: Math.Min(val1: candidate.By, val2: candidate.Ey));
            candidate.LowZ = Math.Min(val1: candidate.Az, val2: Math.Min(val1: candidate.Bz, val2: candidate.Ez));
            candidate.HighX = Math.Max(val1: candidate.Ax, val2: Math.Max(val1: candidate.Bx, val2: candidate.Ex));
            candidate.HighY = Math.Max(val1: candidate.Ay, val2: Math.Max(val1: candidate.By, val2: candidate.Ey));
            candidate.HighZ = Math.Max(val1: candidate.Az, val2: Math.Max(val1: candidate.Bz, val2: candidate.Ez));
        }
        // A sample's distance to a laid-out triangle, and the cosine between its own normal and the triangle's interpolated
        // normal at the nearest point.
        private static (double Distance, double Cosine) Nearest(in Candidate candidate, double px, double py, double pz, Vector3 own, double ownLength, double limit) {
            var (u, v, w) = Closest(ax: candidate.Ax, ay: candidate.Ay, az: candidate.Az, bx: candidate.Bx, by: candidate.By, bz: candidate.Bz, cx: candidate.Ex, cy: candidate.Ey, cz: candidate.Ez, px: px, py: py, pz: pz);
            var dx = ((((u * candidate.Ax) + (v * candidate.Bx)) + (w * candidate.Ex)) - px);
            var dy = ((((u * candidate.Ay) + (v * candidate.By)) + (w * candidate.Ey)) - py);
            var dz = ((((u * candidate.Az) + (v * candidate.Bz)) + (w * candidate.Ez)) - pz);

            var distance = Math.Sqrt(d: (((dx * dx) + (dy * dy)) + (dz * dz)));

            if (distance > limit) { return (distance, -1.0); }

            var (na, nb, nc) = (candidate.Na, candidate.Nb, candidate.Nc);
            var nx = (((u * na.X) + (v * nb.X)) + (w * nc.X));
            var ny = (((u * na.Y) + (v * nb.Y)) + (w * nc.Y));
            var nz = (((u * na.Z) + (v * nb.Z)) + (w * nc.Z));
            var length = (Math.Sqrt(d: (((nx * nx) + (ny * ny)) + (nz * nz))) * ownLength);
            var cosine = ((length > 0.0) ? ((((nx * own.X) + (ny * own.Y)) + (nz * own.Z)) / length) : -1.0);

            return (distance, cosine);
        }
        // Takes a collapse: the edge's two triangles go, the rest about the place take the neighbour's vertices, every
        // measured sample is tracked to its chosen triangle, and the neighbour takes the place's planes.
        private void Commit(List<int> fan, int from, int to, int first, int second, int fromFirst, int toFirst, int toSecond) {
            m_revision++;
            // The target gains the source quadric even for neighbours outside the source fan.
            for (var at = m_fanStart[to]; at < m_fanStart[to + 1]; at++) {
                var triangle = m_fan[at];
                if (!m_alive[triangle]) { continue; }
                for (var corner = 3 * triangle; corner < 3 * triangle + 3; corner++) {
                    m_priceRuns[m_cornerPlace[corner]].Ready = false;
                }
            }
            foreach (var triangle in fan) {
                m_triangleStamps[triangle] = m_revision;
                for (var corner = (3 * triangle); (corner < ((3 * triangle) + 3)); corner++) {
                    m_priceRuns[m_cornerPlace[corner]].Ready = false;
                    m_revisions[m_cornerPlace[corner]] = m_revision;
                    Wake(place: m_cornerPlace[corner]);
                }
                m_tracked[triangle] = -1;
            }

            foreach (var normal in m_making) { m_madeVertices.Add(item: (to, normal)); }
            m_making.Clear();
            m_alive[first] = false;
            m_alive[second] = false;
            m_aliveTriangles -= 2;
            m_touched[from] = m_pass;
            m_touched[to] = m_pass;
            foreach (var triangle in fan) {
                if (!m_alive[triangle]) { continue; }

                var corner = CornerAt(place: from, triangle: triangle);

                m_corners[corner] = Map(vertex: m_corners[corner]);
                m_cornerPlace[corner] = to;

                var (_, next, after) = Around(place: to, triangle: triangle);

                m_changed[next] = m_pass;
                m_changed[after] = m_pass;
            }
            for (var index = 0; (index < m_samples.Count); index++) {
                var (triangle, distance) = m_choices[index];

                m_sampleDistance[m_samples[index]] = distance;
                Track(sample: m_samples[index], triangle: triangle);
            }
            CommitLines(from: from, to: to);
            for (var at = 0; (at < m_strays.Count); at++) {
                m_stray[m_measured[at].Triangle] = m_strays[at];
            }
            for (var term = 0; (term < 10); term++) {
                m_quadrics[((10 * to) + term)] += m_quadrics[((10 * from) + term)];
            }
        }
        private void Track(int sample, int triangle) {
            m_sampleNext[sample] = m_tracked[triangle];
            m_tracked[triangle] = sample;
        }
        private (double, double, double, double, double, double, double, double, double) Positions(int triangle) {
            var a = m_cornerPlace[(3 * triangle)];
            var b = m_cornerPlace[((3 * triangle) + 1)];
            var c = m_cornerPlace[((3 * triangle) + 2)];

            return (m_point[a].X, m_point[a].Y, m_point[a].Z, m_point[b].X, m_point[b].Y, m_point[b].Z, m_point[c].X, m_point[c].Y, m_point[c].Z);
        }
        private static (double X, double Y, double Z) Cross(double ax, double ay, double az, double bx, double by, double bz, double cx, double cy, double cz) {
            var (ux, uy, uz) = ((bx - ax), (by - ay), (bz - az));
            var (vx, vy, vz) = ((cx - ax), (cy - ay), (cz - az));

            return (((uy * vz) - (uz * vy)), ((uz * vx) - (ux * vz)), ((ux * vy) - (uy * vx)));
        }
        // The cost of moving a place's planes to a neighbour: the summed squared distances of both places' planes there.
        private double Cost(int from, int to) {
            var (x, y, z) = (m_point[to].X, m_point[to].Y, m_point[to].Z);

            return (Evaluate(place: from, x: x, y: y, z: z) + Evaluate(place: to, x: x, y: y, z: z));
        }
        private double Evaluate(int place, double x, double y, double z) {
            var q = m_quadrics.GetSpan().Slice(start: (10 * place), length: 10);

            return (((((((((((q[0] * x) * x) + (2.0 * ((q[1] * x) * y))) + (2.0 * ((q[2] * x) * z))) + (2.0 * (q[3] * x))) + ((q[4] * y) * y)) + (2.0 * ((q[5] * y) * z))) + (2.0 * (q[6] * y))) + ((q[7] * z) * z)) + (2.0 * (q[8] * z))) + q[9]);
        }
        // Adds a plane, through a point with a unit normal and a weight, to a place's quadric.
        private void AddPlane(int place, double nx, double ny, double nz, double px, double py, double pz, double weight) {
            var d = -(((nx * px) + (ny * py)) + (nz * pz));
            var q = m_quadrics.GetSpan().Slice(start: (10 * place), length: 10);

            q[0] += (weight * (nx * nx));
            q[1] += (weight * (nx * ny));
            q[2] += (weight * (nx * nz));
            q[3] += (weight * (nx * d));
            q[4] += (weight * (ny * ny));
            q[5] += (weight * (ny * nz));
            q[6] += (weight * (ny * d));
            q[7] += (weight * (nz * nz));
            q[8] += (weight * (nz * d));
            q[9] += (weight * (d * d));
        }
        // Adds a triangle's plane, weighted by its area, to each of its places.
        private void AddFace(int triangle) {
            var (ax, ay, az, bx, by, bz, cx, cy, cz) = Positions(triangle: triangle);
            var (nx, ny, nz) = Cross(ax: ax, ay: ay, az: az, bx: bx, by: by, bz: bz, cx: cx, cy: cy, cz: cz);
            var length = Math.Sqrt(d: (((nx * nx) + (ny * ny)) + (nz * nz)));

            if (!(length > 0.0)) { return; }

            for (var corner = 0; (corner < 3); corner++) {
                AddPlane(nx: (nx / length), ny: (ny / length), nz: (nz / length), place: m_cornerPlace[((3 * triangle) + corner)], px: ax, py: ay, pz: az, weight: (0.5 * length));
            }
        }
        // Adds the plane through an edge standing on one of its triangles to one end's quadric, weighted heavier than a face
        // of the edge's length squared, so moving the end off the edge costs more than moving it across a face.
        private void AddEdge(int place, int other, int triangle) {
            var (ax, ay, az, bx, by, bz, cx, cy, cz) = Positions(triangle: triangle);
            var (fx, fy, fz) = Cross(ax: ax, ay: ay, az: az, bx: bx, by: by, bz: bz, cx: cx, cy: cy, cz: cz);
            var (ex, ey, ez) = ((m_point[other].X - m_point[place].X), (m_point[other].Y - m_point[place].Y), (m_point[other].Z - m_point[place].Z));
            var (nx, ny, nz) = (((ey * fz) - (ez * fy)), ((ez * fx) - (ex * fz)), ((ex * fy) - (ey * fx)));
            var length = Math.Sqrt(d: (((nx * nx) + (ny * ny)) + (nz * nz)));

            if (!(length > 0.0)) { return; }

            AddPlane(nx: (nx / length), ny: (ny / length), nz: (nz / length), place: place, px: m_point[place].X, py: m_point[place].Y, pz: m_point[place].Z, weight: (FeatureWeight * (((ex * ex) + (ey * ey)) + (ez * ez))));
        }
        // The barycentric weights of the point of a triangle nearest a point (Ericson, Real-Time Collision Detection 5.1.5).
        private static (double U, double V, double W) Closest(double ax, double ay, double az, double bx, double by, double bz, double cx, double cy, double cz, double px, double py, double pz) {
            var (abx, aby, abz) = ((bx - ax), (by - ay), (bz - az));
            var (acx, acy, acz) = ((cx - ax), (cy - ay), (cz - az));
            var (apx, apy, apz) = ((px - ax), (py - ay), (pz - az));
            var d1 = (((abx * apx) + (aby * apy)) + (abz * apz));
            var d2 = (((acx * apx) + (acy * apy)) + (acz * apz));

            if ((d1 <= 0.0) && (d2 <= 0.0)) { return (1.0, 0.0, 0.0); }

            var (bpx, bpy, bpz) = ((px - bx), (py - by), (pz - bz));
            var d3 = (((abx * bpx) + (aby * bpy)) + (abz * bpz));
            var d4 = (((acx * bpx) + (acy * bpy)) + (acz * bpz));

            if ((d3 >= 0.0) && (d4 <= d3)) { return (0.0, 1.0, 0.0); }

            var vc = ((d1 * d4) - (d3 * d2));

            if ((vc <= 0.0) && (d1 >= 0.0) && (d3 <= 0.0)) {
                var v = (d1 / (d1 - d3));

                return ((1.0 - v), v, 0.0);
            }

            var (cpx, cpy, cpz) = ((px - cx), (py - cy), (pz - cz));
            var d5 = (((abx * cpx) + (aby * cpy)) + (abz * cpz));
            var d6 = (((acx * cpx) + (acy * cpy)) + (acz * cpz));

            if ((d6 >= 0.0) && (d5 <= d6)) { return (0.0, 0.0, 1.0); }

            var vb = ((d5 * d2) - (d1 * d6));

            if ((vb <= 0.0) && (d2 >= 0.0) && (d6 <= 0.0)) {
                var w = (d2 / (d2 - d6));

                return ((1.0 - w), 0.0, w);
            }

            var va = ((d3 * d6) - (d5 * d4));

            if ((va <= 0.0) && ((d4 - d3) >= 0.0) && ((d5 - d6) >= 0.0)) {
                var w = ((d4 - d3) / ((d4 - d3) + (d5 - d6)));

                return (0.0, (1.0 - w), w);
            }

            var denominator = (1.0 / ((va + vb) + vc));
            var inner = (vb * denominator);
            var outer = (vc * denominator);

            return (((1.0 - inner) - outer), inner, outer);
        }

        // A triangle about a collapsing place as it will be: its corners, its centroid and the radius about it that holds
        // them, its corners' normals and its material.
        private struct Point {
            public double X, Y, Z;
        }
        private struct Candidate {
            public double Ax, Ay, Az, Bx, By, Bz, Ex, Ey, Ez, Cx, Cy, Cz, Radius;
            public double LowX, LowY, LowZ, HighX, HighY, HighZ;
            public int Pa, Pb, Pc, Va, Vb, Vc;
            public Vector3 Na, Nb, Nc;
            public uint Material;
            public int Triangle;
        }
    }
}
