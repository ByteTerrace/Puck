using System.Numerics;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SdfVm;

/// <summary>
/// The bake's first level of detail: a contoured mesh's coplanar triangles merged into the polygons they tile, changing no
/// pixel. The contour carries a quad a lattice cell on every flat face, which every pass that draws or traces the mesh pays
/// for.
/// <para>A region is a connected run of triangles, across edges two triangles share by index, that shade alike everywhere:
/// one material, one member (<see cref="SdfMesh.VertexMembers"/>), one normal bit for bit at every vertex, and every vertex
/// within a few units in the last place of a float of one plane. A vertex only its region's triangles name at its place,
/// and whose triangles close a ring about it, is removed, and the hole its ring leaves is triangulated again from the
/// vertices about it. Every other vertex stays: one an unmerged neighbour names, one two regions share, one on the mesh's
/// open edge. So every region keeps its outline edge for edge, no T-junction opens a crack, and the rasterizer covers each
/// polygon's outline as it did.</para>
/// <para>A straight crease between two regions keeps one vertex per contour cell along it, and those vertices fan slivers
/// across both faces. Asked to (<c>creaseTolerance</c>), the merge also drops a crease vertex where exactly two regions
/// meet at its place, each holding one copy of it on its outline, and both outlines run on to the same two places on
/// either side of it, with it lying within the tolerance of the chord between them. Both copies go together, so the two
/// regions keep one shared edge between the same two places and no crack opens. Each chord carries the most a dropped
/// vertex it now spans lay off it, and a drop is refused once the chord's error would pass the tolerance, so a run of
/// drops moves the surface by no more than the tolerance in all. A curved crease keeps its vertices. On a pane of glass,
/// whose faces meet only at straight creases, this leaves a box's corners.</para>
/// <para>A removal is taken only where exact orientation tests on the vertices' own float coordinates certify it: each new
/// triangle faces as its region does and holds no other vertex of the hole, so together they cover the hole exactly. Each
/// is then improved by flipping edges toward the Delaunay triangulation of the region's remaining vertices where the circle
/// test is certain, so the polygons' triangles are as round as their vertices allow. No vertex moves and none changes its
/// normal, so a region shades as its one normal everywhere, as it did. The merge is a pure function of the mesh, and
/// presentation alone.</para>
/// </summary>
public static class SdfMeshPlanarMerge {
    // How far off a region's plane a vertex may lie, as a share of the larger of its own largest coordinate and its
    // region's first vertex's, or of a metre for vertices nearer the origin: 2^-21, four to eight units in the last place
    // of a float, the rounding the contour's float positions carry. A flat face's vertices lie on its plane to that
    // rounding (an axis-aligned face's share its one coordinate exactly), so no merged surface moves past it.
    private const double PlaneTolerance = (1.0 / (1 << 21));

    /// <summary>Merges a mesh's coplanar triangles into the polygons they tile.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <param name="owner">The workspace owner charged for the merge's tables, or <see langword="null"/> for none.</param>
    /// <returns>The merged mesh, with the same <see cref="SdfMesh.BakeCell"/> and members, and the attributes of the
    /// vertices it keeps; <paramref name="mesh"/> itself when nothing merges or it carries no vertex normals.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    /// <param name="allocator">The native allocator the merge's lists come from, so a background bake's scratch never reaches the collector, or <see langword="null"/> to rent them.</param>
    /// <param name="creaseTolerance">The farthest, in metres, the merge may move a straight crease between two regions to
    /// drop its vertices; zero or less keeps every crease vertex, as the merge changes no pixel then.</param>
    public static SdfMesh Merge(SdfMesh mesh, IAllocationObserver? owner = null, IAllocator? allocator = null, float creaseTolerance = 0f) {
        using var merging = BeginMerge(allocator: allocator, creaseTolerance: creaseTolerance, mesh: mesh, owner: owner);

        while (!merging.Advance(budget: WorkBudget.Unbounded)) { }

        return merging.Take();
    }
    /// <summary>Begins <see cref="Merge"/> as resumable work, which reads nothing until its first step: each
    /// <see cref="Merging.Advance"/> runs it on from where the last stopped, and once one answers <see langword="true"/>,
    /// <see cref="Merging.Take"/> returns <see cref="Merge"/>'s mesh bit for bit, whatever budgets cut it.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <param name="owner">The workspace owner charged for the merge's tables, or <see langword="null"/> for none.</param>
    /// <param name="allocator">The native allocator the merge's lists come from, or <see langword="null"/> to rent
    /// them.</param>
    /// <param name="creaseTolerance">The farthest, in metres, the merge may move a straight crease (<see cref="Merge"/>).</param>
    /// <returns>The merge, which its caller disposes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static Merging BeginMerge(SdfMesh mesh, IAllocationObserver? owner = null, IAllocator? allocator = null, float creaseTolerance = 0f) {
        ArgumentNullException.ThrowIfNull(argument: mesh);

        return new Merging(allocator: allocator, creaseTolerance: creaseTolerance, mesh: mesh, owner: owner);
    }

    /// <summary>
    /// A merge (<see cref="Merge"/>) run in steps (<see cref="IResumableWork"/>). Its cursor, its tables (native, in its own
    /// workspace) and its partial mesh are its own between steps, which never overlap and may run on different threads;
    /// it holds the mesh's planes from its first step to its last. It resumes between its phases and inside each loop over
    /// the mesh's vertices, half-edges, triangles, regions' fronts, removals and crease drops; its sorts run in steps
    /// (each a total order, so the order a step leaves is the whole sort's). An exception a step throws is the one
    /// <see cref="Merge"/> throws, and the merge is then only disposed.
    /// </summary>
    public sealed class Merging : IResumableWork, IDisposable {
        private readonly SdfMesh m_mesh;
        private readonly IAllocationObserver? m_owner;
        private readonly IAllocator? m_allocator;
        private readonly float m_creaseTolerance;
        private RentedScope? m_scope;
        // The mesh whose need the merge holds across its steps (SdfMesh.Held lives one call), released with its workspace.
        private SdfMesh? m_held;
        private Merger? m_merger;
        private SdfMesh? m_merged;
        private bool m_stepping;
        private bool m_disposed;

        internal Merging(SdfMesh mesh, IAllocationObserver? owner, IAllocator? allocator, float creaseTolerance) {
            m_mesh = mesh;
            m_owner = owner;
            m_allocator = allocator;
            m_creaseTolerance = creaseTolerance;
        }

        /// <inheritdoc/>
        /// <exception cref="ObjectDisposedException">The merge was disposed before it ended.</exception>
        /// <exception cref="InvalidOperationException">An earlier step threw.</exception>
        public bool Advance(WorkBudget budget) {
            if (m_merged is not null) { return true; }
            ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
            if (m_stepping) { throw new InvalidOperationException(message: "A step of the merge threw, so it can only be disposed."); }
            // Stands while the step runs, and so after a step that throws.
            m_stepping = true;

            var ended = Step(budget: budget);

            m_stepping = false;

            return ended;
        }
        /// <summary>Returns the merged mesh, once <see cref="Advance"/> has answered <see langword="true"/>: what
        /// <see cref="Merge"/> returns, which disposing the merge leaves as it is.</summary>
        /// <returns>The merged mesh.</returns>
        /// <exception cref="InvalidOperationException">The merge has not ended.</exception>
        public SdfMesh Take() => (m_merged ?? throw new InvalidOperationException(message: "The merge has not ended."));
        /// <summary>Releases the merge's workspace and its hold on the mesh's planes; the merged mesh, once taken, lives on.</summary>
        public void Dispose() {
            m_disposed = true;
            m_merger = null;
            Release();
        }

        private bool Step(WorkBudget budget) {
            if (m_merger is null) {
                if (!m_mesh.HasNormals || (m_mesh.TriangleCount < 2)) {
                    m_merged = m_mesh;
                    return true;
                }
                m_scope = new RentedScope(allocator: m_allocator, owner: m_owner);
                // The merger reads the mesh's planes throughout its run and builds a new mesh of them: the hold's need stands
                // past this step, until Release.
                var held = m_mesh.Hold();

                m_held = m_mesh;
                m_merger = new Merger(held: in held, scope: m_scope, creaseTolerance: m_creaseTolerance);
            }
            if (!m_merger.Advance(budget: budget)) { return false; }
            m_merged = m_merger.Merged;
            m_merger = null;
            Release();

            return true;
        }
        private void Release() {
            if (m_held is { } held) {
                m_held = null;
                held.Unneed();
            }
            m_scope?.Dispose();
            m_scope = null;
        }
    }
    /// <summary>
    /// Makes a mesh's near-coplanar regions coplanar so <see cref="Merge"/> merges them: a region is a connected run of
    /// triangles, across edges two triangles share by index, of one material and one member, whose face normals and vertex
    /// normals turn by at most <paramref name="degrees"/> from its first triangle's face normal and whose vertices lie within
    /// <paramref name="distance"/> of that triangle's plane. A grown region's plane is then refitted to its triangles by
    /// area where every vertex stays within <paramref name="distance"/> of the fit. Each vertex of a region of two or more
    /// triangles moves onto the region's plane and takes its normal; a vertex belongs to one region at most, and a
    /// position to two, whose copies move onto the line the two planes meet on when it lies within twice
    /// <paramref name="distance"/>, so a crease between two flattened faces runs straight. Unlike <see cref="Merge"/> this
    /// moves the surface and changes shading within the supplied bounds. Field levels and glass use it before merging
    /// because sampled gradients on one flat face can vary, which <see cref="Merge"/> reads as different faces.
    /// A pure function of the mesh, deterministic in triangle order.
    /// </summary>
    /// <param name="mesh">The mesh.</param>
    /// <param name="distance">The farthest a vertex moves onto its region's plane, in metres; zero or less moves
    /// none.</param>
    /// <param name="degrees">The most a region's face or vertex normal turns from its plane's, in degrees.</param>
    /// <returns>The flattened mesh, with the same cell, members and enclosure; <paramref name="mesh"/> itself when it
    /// carries no vertex normals or no region holds two triangles.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static SdfMesh Flatten(SdfMesh mesh, float distance, float degrees) {
        using var flattening = BeginFlatten(degrees: degrees, distance: distance, mesh: mesh);

        while (!flattening.Advance(budget: WorkBudget.Unbounded)) { }

        return flattening.Take();
    }
    /// <summary>Begins <see cref="Flatten"/> as resumable work, which reads nothing until its first step: each
    /// <see cref="Flattening.Advance"/> runs it on from where the last stopped, and once one answers <see langword="true"/>,
    /// <see cref="Flattening.Take"/> returns <see cref="Flatten"/>'s mesh bit for bit, whatever budgets cut it.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <param name="distance">The farthest a vertex moves onto its region's plane, in metres; zero or less moves
    /// none.</param>
    /// <param name="degrees">The most a region's face or vertex normal turns from its plane's, in degrees.</param>
    /// <returns>The flattening, which its caller disposes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static Flattening BeginFlatten(SdfMesh mesh, float distance, float degrees) {
        ArgumentNullException.ThrowIfNull(argument: mesh);

        return new Flattening(degrees: degrees, distance: distance, mesh: mesh);
    }

    /// <summary>
    /// A flattening (<see cref="Flatten"/>) run in steps (<see cref="IResumableWork"/>). Its cursor, its tables (native, in
    /// its own workspace) and its partial mesh are its own between steps, which never overlap and may run on different
    /// threads; it holds the mesh's planes from its first step to its last. It resumes between its phases and inside each
    /// loop over the mesh's half-edges, edge runs, triangles, regions' fronts and vertices; its edge pairing's sort runs in
    /// steps (each half-edge's key and number, a total order, so the order a step leaves is the whole sort's), and a
    /// grown region's plane is fitted in one step. An exception a step throws is the one <see cref="Flatten"/> throws, and
    /// the flattening is then only disposed.
    /// </summary>
    public sealed class Flattening : IResumableWork, IDisposable {
        // The flattening's phases, in order: the checks and the workspace; each half-edge's edge key; the keys sorted; the
        // edges two triangles share paired; each triangle's face normal; the regions grown; the positions and normals
        // copied; and each vertex moved onto its region's plane and each region's vertices turned to its normal.
        private enum Phase : byte { Start, Keyed, Sorted, Paired, Faces, Grown, Positions, Normals, Moved, Turned, Ended }

        private readonly SdfMesh m_mesh;
        private readonly float m_distance;
        private readonly float m_degrees;
        private Phase m_phase;
        private int m_cursor;
        private bool m_stepping;
        private bool m_disposed;
        private RentedScope? m_scope;
        // The mesh whose need the flattening holds across its steps (SdfMesh.Held lives one call), and its planes.
        private SdfMesh? m_held;
        private ReadOnlyMemory<Vector3> m_positions;
        private ReadOnlyMemory<Vector3> m_normals;
        private ReadOnlyMemory<uint> m_indices;
        private ReadOnlyMemory<uint> m_materials;
        private ReadOnlyMemory<byte> m_members;
        private ReadOnlyMemory<int> m_site;
        private float m_cosine;
        // Each triangle's face normal; the triangle across each half-edge (corner k of a triangle names its edge from corner
        // k to the next), or -1 where a number of triangles other than two share that edge; and the half-edges keyed by
        // their edge (PackedIntPair.PackUnordered) and number, sorted so the half-edges of one edge run together, with the
        // sort's scratch and cursor.
        private OwnedBuffer<Vector3> m_faces = null!;
        private OwnedBuffer<int> m_across = null!;
        private OwnedBuffer<(long Key, int Half)> m_keys = null!;
        private OwnedBuffer<(long Key, int Half)> m_scratch = null!;
        private SdfMeshSteppedSort<(long Key, int Half), ItemThenIndexOrder<long>> m_sort;
        // The regions: each triangle's, each vertex's, each position's first and second, the regions' planes, the
        // positions and vertices claimed in claim order, and the region growing's breadth-first frontier (a triangle joins
        // a region once, so it is queued once).
        private OwnedBuffer<int> m_regionOf = null!;
        private OwnedBuffer<int> m_vertexRegion = null!;
        private OwnedBuffer<int> m_siteRegion = null!;
        private OwnedBuffer<int> m_siteOther = null!;
        private OwnedBuffer<(Vector3 Normal, double Offset)> m_planes = null!;
        private OwnedBuffer<int> m_claimedSites = null!;
        private OwnedBuffer<int> m_claimedVertices = null!;
        private OwnedBuffer<int> m_queue = null!;
        // The region growing or tried: whether one grows, its number, seed plane, material and member, its triangles
        // taken and read, and the claims' lengths before it.
        private bool m_growing;
        private int m_region;
        private Vector3 m_normal;
        private double m_offset;
        private uint m_material;
        private byte m_member;
        private int m_seed;
        private int m_taken;
        private int m_read;
        private int m_siteMark;
        private int m_vertexMark;
        // The flattened mesh's positions and normals, and the mesh.
        private Memory<Vector3> m_moved;
        private Memory<Vector3> m_turned;
        private SdfMesh? m_flattened;

        internal Flattening(SdfMesh mesh, float distance, float degrees) {
            m_mesh = mesh;
            m_distance = distance;
            m_degrees = degrees;
        }

        /// <inheritdoc/>
        /// <exception cref="ObjectDisposedException">The flattening was disposed before it ended.</exception>
        /// <exception cref="InvalidOperationException">An earlier step threw.</exception>
        public bool Advance(WorkBudget budget) {
            if (m_flattened is not null) { return true; }
            ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
            if (m_stepping) { throw new InvalidOperationException(message: "A step of the flattening threw, so it can only be disposed."); }
            // Stands while the step runs, and so after a step that throws.
            m_stepping = true;
            while (m_phase != Phase.Ended) {
                if (!Step(budget: budget)) { break; }
                if ((m_phase != Phase.Ended) && budget.Spent) { break; }
            }
            m_stepping = false;

            return (m_phase == Phase.Ended);
        }
        /// <summary>Returns the flattened mesh, once <see cref="Advance"/> has answered <see langword="true"/>: what
        /// <see cref="Flatten"/> returns, which disposing the flattening leaves as it is.</summary>
        /// <returns>The flattened mesh.</returns>
        /// <exception cref="InvalidOperationException">The flattening has not ended.</exception>
        public SdfMesh Take() => (m_flattened ?? throw new InvalidOperationException(message: "The flattening has not ended."));
        /// <summary>Releases the flattening's workspace and its hold on the mesh's planes; the flattened mesh, once taken,
        /// lives on.</summary>
        public void Dispose() {
            m_disposed = true;
            Release();
        }

        // Runs the phase under way until it ends and the next is entered (true), or stops at one of its resume points.
        private bool Step(WorkBudget budget) => m_phase switch {
            Phase.Start => Start(),
            Phase.Keyed => Keyed(budget: budget),
            Phase.Sorted => Sorted(budget: budget),
            Phase.Paired => Paired(budget: budget),
            Phase.Faces => Faces(budget: budget),
            Phase.Grown => Grown(budget: budget),
            Phase.Positions => Positions(budget: budget),
            Phase.Normals => Normals(budget: budget),
            Phase.Moved => Moved(budget: budget),
            Phase.Turned => Turned(budget: budget),
            _ => true,
        };
        // Enters a phase at the start of its loop.
        private bool Enter(Phase phase) {
            m_phase = phase;
            m_cursor = 0;

            return true;
        }
        // Ends the flattening with its mesh, releasing its workspace.
        private bool End(SdfMesh flattened) {
            m_flattened = flattened;
            Release();

            return Enter(phase: Phase.Ended);
        }
        private void Release() {
            if (m_held is { } held) {
                m_held = null;
                held.Unneed();
            }
            m_scope?.Dispose();
            m_scope = null;
        }

        private bool Start() {
            var mesh = m_mesh;
            var triangles = mesh.TriangleCount;

            if (!mesh.HasNormals || (triangles < 2) || !(m_distance > 0f)) { return End(flattened: mesh); }

            // The flattening reads the mesh's planes under a need held past this step, until Release.
            var held = mesh.Hold();

            m_held = mesh;
            (m_positions, m_normals, m_indices, m_materials) = (held.Positions, held.Normals, held.Indices, held.TriangleMaterials);
            m_members = mesh.VertexMembers;
            m_cosine = MathF.Cos(x: float.DegreesToRadians(degrees: m_degrees));
            // The flattening's tables are native scratch, so a bake's flattening of every level gives the collector nothing.
            m_scope = new RentedScope(mesh.Products?.Owner, mesh.Products?.Allocator);
            m_planes = m_scope.RentList<(Vector3 Normal, double Offset)>();
            m_faces = m_scope.Buffer<Vector3>(length: triangles);
            m_across = m_scope.Buffer<int>(length: (3 * triangles));
            m_keys = m_scope.Buffer<(long Key, int Half)>(length: (3 * triangles));
            m_scratch = m_scope.Buffer<(long Key, int Half)>(length: (3 * triangles));

            return Enter(phase: Phase.Keyed);
        }
        // Pairs the edges two triangles share: the half-edges sorted by their unordered edge's key run together, and a run
        // of two pairs. Each half-edge is keyed first.
        private bool Keyed(WorkBudget budget) {
            var indices = m_indices.Span;
            var done = 0;

            while (m_cursor < indices.Length) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var half = m_cursor++;
                var from = indices[half];
                var to = indices[(((half % 3) == 2) ? (half - 2) : (half + 1))];

                m_keys[half] = (PackedIntPair.PackUnordered(a: ((int)from), b: ((int)to)), half);
            }
            m_across.GetSpan().Fill(value: -1);
            m_sort = new(count: indices.Length);

            return Enter(phase: Phase.Sorted);
        }
        // The half-edges sorted by key, then number: a run's order decides nothing, since a run of two pairs its half-edges
        // either way round and any other run pairs none, and the numbers make the order total.
        private bool Sorted(WorkBudget budget) => (m_sort.Advance(budget: budget, items: m_keys.GetSpan(), scratch: m_scratch.GetSpan()) && Enter(phase: Phase.Paired));
        private bool Paired(WorkBudget budget) {
            var keys = m_keys.GetSpan();
            var done = 0;

            while (m_cursor < keys.Length) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var run = m_cursor;
                var end = (run + 1);

                while ((end < keys.Length) && (keys[end].Key == keys[run].Key)) { end++; }
                if ((end - run) == 2) {
                    m_across[keys[run].Half] = (keys[(run + 1)].Half / 3);
                    m_across[keys[(run + 1)].Half] = (keys[run].Half / 3);
                }
                m_cursor = end;
            }

            return Enter(phase: Phase.Faces);
        }
        private bool Faces(WorkBudget budget) {
            var positions = m_positions.Span;
            var indices = m_indices.Span;
            var triangles = m_mesh.TriangleCount;
            var done = 0;

            while (m_cursor < triangles) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var triangle = m_cursor++;

                m_faces[triangle] = SdfMeshAudit.FaceNormal(a: positions[((int)indices[(3 * triangle)])], b: positions[((int)indices[((3 * triangle) + 1)])], c: positions[((int)indices[((3 * triangle) + 2)])]);
            }

            // A vertex belongs to one region at most, and a position to two at most: a crease's two copies each join the
            // region on their side, and every copy at the position moves to the line where the two planes meet, so no edge
            // the vertices at one position share opens and the crease between two flattened faces runs straight.
            var scope = m_scope!;
            var vertices = m_positions.Length;

            m_site = m_mesh.Sites(scope);
            m_regionOf = scope.Buffer<int>(length: triangles);
            m_vertexRegion = scope.Buffer<int>(length: vertices);
            m_siteRegion = scope.Buffer<int>(length: vertices);
            m_siteOther = scope.Buffer<int>(length: vertices);
            m_claimedSites = scope.RentList<int>();
            m_claimedVertices = scope.RentList<int>();
            m_queue = scope.Buffer<int>(length: triangles);
            m_regionOf.GetSpan().Fill(value: -1);
            m_vertexRegion.GetSpan().Fill(value: -1);
            m_siteRegion.GetSpan().Fill(value: -1);
            m_siteOther.GetSpan().Fill(value: -1);

            return Enter(phase: Phase.Grown);
        }
        // A triangle joins the region tried when its face and each vertex face along the plane, each vertex lies near it,
        // no vertex belongs to another region, and each vertex's position belongs to no other region, or to one other whose
        // plane meets this one on a line within twice the distance of the position.
        private bool Fits(int triangle) {
            var positions = m_positions.Span;
            var normals = m_normals.Span;
            var indices = m_indices.Span;
            var site = m_site.Span;
            var (materials, members) = (m_materials, m_members);
            var (region, normal, offset) = (m_region, m_normal, m_offset);

            if ((m_regionOf[triangle] >= 0) || (Vector3.Dot(vector1: m_faces[triangle], vector2: normal) < m_cosine) || (((materials.Length == 0) ? 0u : materials.Span[triangle]) != m_material)) { return false; }
            for (var corner = 0; (corner < 3); corner++) {
                var vertex = ((int)indices[((3 * triangle) + corner)]);
                var point = positions[vertex];
                var place = site[vertex];

                if (((m_vertexRegion[vertex] >= 0) && (m_vertexRegion[vertex] != region)) ||
                    ((members.Length != 0) && (members.Span[vertex] != m_member)) ||
                    (Vector3.Dot(vector1: normals[vertex], vector2: normal) < m_cosine) ||
                    !(Math.Abs(value: (VectorFunctions.DotWide(first: normal, second: point) - offset)) <= m_distance)) { return false; }
                if ((m_siteRegion[place] < 0) || (m_siteRegion[place] == region) || (m_siteOther[place] == region)) { continue; }
                // A third region at a position, or one vertex on both sides of a crease, keeps the position as it is.
                if ((m_siteOther[place] >= 0) || (m_vertexRegion[vertex] == region)) { return false; }
                if (Crease(first: (normal, offset), second: m_planes[m_siteRegion[place]], point: point, parallel: m_cosine, reach: (2f * m_distance)) is null) { return false; }
            }

            return true;
        }
        // Takes a triangle into the region growing, claiming its vertices and positions.
        private void Claim(int triangle) {
            var indices = m_indices.Span;
            var site = m_site.Span;
            var region = m_region;

            m_regionOf[triangle] = region;
            m_queue[m_taken++] = triangle;
            for (var corner = 0; (corner < 3); corner++) {
                var vertex = ((int)indices[((3 * triangle) + corner)]);
                var place = site[vertex];

                if (m_vertexRegion[vertex] < 0) {
                    m_vertexRegion[vertex] = region;
                    m_claimedVertices.Add(item: vertex);
                }
                if (m_siteRegion[place] < 0) {
                    m_siteRegion[place] = region;
                    m_claimedSites.Add(item: place);
                } else if ((m_siteRegion[place] != region) && (m_siteOther[place] < 0)) {
                    m_siteOther[place] = region;
                    m_claimedSites.Add(item: place);
                }
            }
        }
        // A grown region's plane: the least-squares plane of its triangles by area (their summed area vectors, through
        // their area-weighted centroid), where every vertex lies within the distance of it; else the seed's, which the
        // region grew against. The seed is one contour triangle whose facing carries the field's noise, which tilts a long
        // face's plane enough to turn its slivers at a corner past the neighbouring face.
        private (Vector3 Normal, double Offset) Fitted(Vector3 normal, double offset, ReadOnlySpan<int> taken) {
            var positions = m_positions.Span;
            var indices = m_indices.Span;
            var (sum, moment, area) = (Vector3.Zero, 0.0, 0.0);

            foreach (var triangle in taken) {
                var (a, b, c) = (positions[((int)indices[(3 * triangle)])], positions[((int)indices[((3 * triangle) + 1)])], positions[((int)indices[((3 * triangle) + 2)])]);
                var cross = Vector3.Cross(vector1: (b - a), vector2: (c - a));

                sum += cross;
                area += cross.Length();
            }
            if (!(sum.LengthSquared() > 0f)) { return (normal, offset); }

            var fitted = Vector3.Normalize(value: sum);

            foreach (var triangle in taken) {
                var (a, b, c) = (positions[((int)indices[(3 * triangle)])], positions[((int)indices[((3 * triangle) + 1)])], positions[((int)indices[((3 * triangle) + 2)])]);

                moment += (Vector3.Cross(vector1: (b - a), vector2: (c - a)).Length() * ((VectorFunctions.DotWide(first: fitted, second: a) + VectorFunctions.DotWide(first: fitted, second: b) + VectorFunctions.DotWide(first: fitted, second: c)) / 3.0));
            }

            var through = (moment / area);

            foreach (var triangle in taken) {
                for (var corner = 0; (corner < 3); corner++) {
                    if (!(Math.Abs(value: (VectorFunctions.DotWide(first: fitted, second: positions[((int)indices[((3 * triangle) + corner)])]) - through)) <= m_distance)) { return (normal, offset); }
                }
            }

            return (fitted, through);
        }
        // Grows the regions, one item a step of the loop: the growing region's next front triangle read, a grown region
        // closed (a lone triangle's claims undone, a larger region's plane fitted), or the next seed tried.
        private bool Grown(WorkBudget budget) {
            var positions = m_positions.Span;
            var indices = m_indices.Span;
            var materials = m_materials.Span;
            var members = m_members.Span;
            var triangles = m_mesh.TriangleCount;
            var done = 0;

            while (true) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }
                if (m_growing) {
                    if (m_read < m_taken) {
                        var triangle = m_queue[m_read++];

                        for (var corner = 0; (corner < 3); corner++) {
                            var other = m_across[((3 * triangle) + corner)];

                            if ((other >= 0) && Fits(triangle: other)) { Claim(triangle: other); }
                        }
                        continue;
                    }
                    m_growing = false;
                    // A lone triangle merges with nothing: it keeps its own vertices and leaves them to another region.
                    // Every claim since the marks is this region's.
                    if (m_taken < 2) {
                        m_regionOf[m_seed] = -2;
                        for (var at = m_siteMark; (at < m_claimedSites.Length); at++) {
                            var place = m_claimedSites[at];

                            if (m_siteOther[place] == m_region) { m_siteOther[place] = -1; } else { m_siteRegion[place] = -1; }
                        }
                        for (var at = m_vertexMark; (at < m_claimedVertices.Length); at++) { m_vertexRegion[m_claimedVertices[at]] = -1; }
                        m_claimedSites.Resize(length: m_siteMark, clear: false);
                        m_claimedVertices.Resize(length: m_vertexMark, clear: false);
                        continue;
                    }
                    m_planes.Add(item: Fitted(normal: m_normal, offset: m_offset, taken: m_queue.GetSpan()[..m_taken]));
                    continue;
                }
                if (m_cursor >= triangles) { break; }

                var seed = m_cursor++;

                if ((m_regionOf[seed] >= 0) || (m_faces[seed] == Vector3.Zero)) { continue; }

                var normal = m_faces[seed];
                var (sa, sb, sc) = (positions[((int)indices[(3 * seed)])], positions[((int)indices[((3 * seed) + 1)])], positions[((int)indices[((3 * seed) + 2)])]);

                m_region = m_planes.Length;
                m_normal = normal;
                m_offset = (((VectorFunctions.DotWide(first: normal, second: sa) + VectorFunctions.DotWide(first: normal, second: sb)) + VectorFunctions.DotWide(first: normal, second: sc)) / 3.0);
                m_material = (materials.IsEmpty ? 0u : materials[seed]);
                m_member = (members.IsEmpty ? SdfMesh.NoMember : members[((int)indices[(3 * seed)])]);
                if (!Fits(triangle: seed)) { continue; }
                m_seed = seed;
                (m_taken, m_read) = (0, 0);
                (m_siteMark, m_vertexMark) = (m_claimedSites.Length, m_claimedVertices.Length);
                Claim(triangle: seed);
                m_growing = true;
            }
            if (m_planes.Length == 0) { return End(flattened: m_mesh); }
            m_moved = SdfMeshStorage.WritePlane<Vector3>(m_mesh.Products, m_positions.Length);

            return Enter(phase: Phase.Positions);
        }
        private bool Positions(WorkBudget budget) {
            if (!SdfMeshSteps.Copy(budget: budget, copied: ref m_cursor, destination: m_moved.Span, source: m_positions.Span)) { return false; }
            m_turned = SdfMeshStorage.WritePlane<Vector3>(m_mesh.Products, m_normals.Length);

            return Enter(phase: Phase.Normals);
        }
        private bool Normals(WorkBudget budget) =>
            (SdfMeshSteps.Copy(budget: budget, copied: ref m_cursor, destination: m_turned.Span, source: m_normals.Span) && Enter(phase: Phase.Moved));
        private bool Moved(WorkBudget budget) {
            var positions = m_positions.Span;
            var site = m_site.Span;
            var moved = m_moved.Span;
            var done = 0;

            while (m_cursor < positions.Length) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var vertex = m_cursor++;
                var place = site[vertex];

                if (m_siteRegion[place] < 0) { continue; }

                var point = positions[vertex];

                if (m_siteOther[place] >= 0) {
                    // Fits took the second region where its seed plane met the first within reach. The fitted planes may
                    // meet farther off, and then the position takes the first plane alone; every copy at it moves alike.
                    if (Crease(first: m_planes[m_siteRegion[place]], second: m_planes[m_siteOther[place]], point: point, parallel: m_cosine, reach: (2f * m_distance)) is { } meet) {
                        moved[vertex] = meet;
                        continue;
                    }
                }

                var (normal, offset) = m_planes[m_siteRegion[place]];
                var off = (VectorFunctions.DotWide(first: normal, second: point) - offset);

                moved[vertex] = new Vector3(x: ((float)(point.X - (off * normal.X))), y: ((float)(point.Y - (off * normal.Y))), z: ((float)(point.Z - (off * normal.Z))));
            }

            return Enter(phase: Phase.Turned);
        }
        private SdfMesh.Construction? m_check;

        private bool Turned(WorkBudget budget) {
            var indices = m_indices.Span;
            var turned = m_turned.Span;
            var done = 0;

            while (m_cursor < indices.Length) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var at = m_cursor++;

                if (m_regionOf[(at / 3)] >= 0) { turned[(int)indices[at]] = m_planes[m_regionOf[(at / 3)]].Normal; }
            }

            var mesh = m_mesh;

            m_check ??= new SdfMesh.Construction(indices: (mesh.LetsGoPlanes ? SdfMeshStorage.Copy(mesh.Products, m_indices) : m_indices), members: mesh.Members, normals: m_turned, positions: m_moved,
                triangleMaterials: (mesh.LetsGoPlanes ? SdfMeshStorage.Copy(mesh.Products, m_materials) : m_materials), vertexMembers: mesh.VertexMembers, influences: mesh.Influences);
            if (!m_check.Advance(budget)) { return false; }
            return End(flattened: new SdfMesh(m_check) {
                BakeCell = mesh.BakeCell,
                Encloses = mesh.Encloses,
                Products = mesh.Products,
            });
        }
    }

    // One merge's state: the triangles as a pool of three half-edges each (half-edge h runs from corner h to the next corner
    // of its triangle), their twins by vertex index, the region of each, and per vertex its alive triangles' count and one
    // half-edge leaving it. The merge runs in phases (Phase), each loop's cursor kept between steps (Advance).
    private sealed class Merger {
        // The merge's phases, in order: each vertex's plane coordinates; the half-edge pool; the twins (each vertex's
        // outgoing half-edges counted, started, filled, then each half-edge's twin); the triangles a region may take; the
        // regions grown; the candidates named by place, listed, and ordered; the removals; the crease copies paired,
        // ordered and dropped; and the merged mesh's triangles kept, its vertices numbered and copied, and its indices
        // remapped.
        private enum Phase : byte { Planes, Corners, Counted, Started, Outgoing, Twinned, Eligible, Grown, Named, Listed, Ordered, Removed, Paired, Sorted, Dropped, Kept, Numbered, Copied, Remapped, Ended }

        private readonly SdfMesh m_mesh;
        private Phase m_phase;
        private int m_cursor;
        // The mesh's planes, read while the merge's hold stands (Merging).
        private readonly ReadOnlyMemory<Vector3> m_positions;
        private readonly ReadOnlyMemory<Vector3> m_normals;
        private readonly ReadOnlyMemory<uint> m_indices;
        private readonly ReadOnlyMemory<uint> m_materials;
        private readonly RentedScope m_scope;
        private readonly int m_triangles;
        private readonly int m_vertices;
        private readonly ReadOnlyMemory<int> m_site;
        private readonly OwnedBuffer<float> m_u;
        private readonly OwnedBuffer<float> m_w;
        private readonly OwnedBuffer<int> m_corners;
        private readonly OwnedBuffer<int> m_twins;
        private readonly OwnedBuffer<int> m_regionOf;
        private readonly OwnedBuffer<bool> m_alive;
        private readonly OwnedBuffer<int> m_degree;
        private readonly OwnedBuffer<int> m_leave;

        private int m_removedTriangles;
        // How far a dropped crease vertex may lie off the chord that replaces it, in metres (Merge's creaseTolerance), and
        // per chord between two sites (CreaseKey) the most a vertex dropped under it lies off it.
        private readonly float m_creaseTolerance;
        private readonly OwnedLongMap<float> m_chordError;
        private readonly OwnedBuffer<(int A, int B, int C)> m_firstEars;
        private readonly OwnedBuffer<int> m_firstRing;
        private readonly OwnedBuffer<int> m_firstPolygon;
        private readonly OwnedBuffer<int> m_firstOuter;

        // Scratch every removal reuses.
        private readonly OwnedBuffer<int> m_ring;
        private readonly OwnedBuffer<int> m_polygon;
        private readonly OwnedBuffer<int> m_outer;
        private readonly OwnedBuffer<(int A, int B, int C)> m_ears;
        private readonly Stack<int> m_flips = new();
        private readonly OwnedBuffer<int> m_previous;
        private readonly OwnedBuffer<int> m_following;
        private readonly OwnedBuffer<int> m_outside;

        // Twins' tables: each vertex's first half-edge in the outgoing list, the outgoing half-edges vertex by vertex, and
        // how many of each vertex's are filled.
        private OwnedBuffer<int> m_starts = null!;
        private OwnedBuffer<int> m_outgoing = null!;
        private OwnedBuffer<int> m_filled = null!;
        // Regions' state: the triangles that may join one; the front of the region growing, its plane, material, member,
        // seed triangle, number and size, and whether one is growing; and the regions grown and whether one holds two
        // triangles.
        private OwnedBuffer<bool> m_eligible = null!;
        private readonly Queue<int> m_front = new();
        private Plane3 m_plane;
        private uint m_material;
        private byte m_member;
        private int m_seed;
        private int m_region;
        private int m_size;
        private bool m_growing;
        private int m_regions;
        private bool m_any;
        // Candidates' tables: the vertex (or None or Blocked) naming each site and its region, and the candidates; and the
        // scratch and cursor of the sort under way, the candidates' or the crease sites'.
        private OwnedBuffer<int> m_named = null!;
        private OwnedBuffer<int> m_namedRegion = null!;
        private OwnedBuffer<(uint Order, int Vertex)> m_candidates = null!;
        private OwnedBuffer<(uint Order, int Vertex)> m_scratch = null!;
        private SdfMeshSteppedSort<(uint Order, int Vertex), ItemThenIndexOrder<uint>> m_sort;
        // DropCreases' tables: each crease site's two vertex copies (the second -1 for none or a dropped crease, -2 for a
        // corner), the crease sites in their scattered order, and whether the pass under way dropped one.
        private OwnedBuffer<int> m_creaseFirst = null!;
        private OwnedBuffer<int> m_creaseSecond = null!;
        private OwnedBuffer<(uint Order, int Site)> m_creaseOrder = null!;
        private bool m_dropped;
        // Build's planes and tables: the merged triangles' indices and materials, each vertex's new number (or -1), the
        // triangles and vertices kept so far, each site's first kept vertex, and the kept vertices' attributes.
        private Memory<uint> m_builtIndices;
        private Memory<uint> m_builtMaterials;
        private OwnedBuffer<int> m_remap = null!;
        private int m_at;
        private int m_kept;
        private Memory<int> m_keptSites;
        private OwnedBuffer<int> m_firstKept = null!;
        private Memory<Vector3> m_keptPositions;
        private Memory<Vector3> m_keptNormals;
        private Memory<byte> m_keptMembers;
        private Memory<SdfMeshInfluence> m_keptInfluences;

        private const int None = -1;
        private const int Blocked = -2;

        // The tables are rented through the scope the caller disposes; a rented array can be longer than asked for, so each
        // read is bounded by the vertex or triangle count. The loops that fill them are the merge's first phases.
        public Merger(in SdfMesh.Held held, RentedScope scope, float creaseTolerance) {
            var mesh = held.Mesh;

            m_mesh = mesh;
            m_creaseTolerance = creaseTolerance;
            m_positions = held.Positions;
            m_normals = held.Normals;
            m_indices = held.Indices;
            m_materials = held.TriangleMaterials;
            m_scope = scope;
            m_chordError = scope.LongMap<float>();
            m_firstEars = scope.RentList<(int A, int B, int C)>();
            m_firstRing = scope.RentList<int>();
            m_firstPolygon = scope.RentList<int>();
            m_firstOuter = scope.RentList<int>();
            m_ring = scope.RentList<int>();
            m_polygon = scope.RentList<int>();
            m_outer = scope.RentList<int>();
            m_ears = scope.RentList<(int A, int B, int C)>();
            m_previous = scope.RentList<int>();
            m_following = scope.RentList<int>();
            m_outside = scope.RentList<int>();
            m_triangles = mesh.TriangleCount;

            var vertices = m_positions.Length;

            m_vertices = vertices;
            m_site = mesh.Sites(scope);
            m_u = scope.Buffer<float>(length: vertices);
            m_w = scope.Buffer<float>(length: vertices);
            m_corners = scope.Buffer<int>(length: (3 * m_triangles));
            m_twins = scope.Buffer<int>(length: (3 * m_triangles));
            m_regionOf = scope.Buffer<int>(length: m_triangles);
            m_alive = scope.Buffer<bool>(length: m_triangles);
            m_degree = scope.Buffer<int>(length: vertices, clear: true);
            m_leave = scope.Buffer<int>(length: vertices, clear: true);
            m_alive.GetSpan().Fill(value: true);
        }

        /// <summary>Gets the merged mesh once the merge has ended: the mesh itself when no region holds two triangles or
        /// nothing was removed.</summary>
        public SdfMesh? Merged { get; private set; }

        // Runs the merge on from where it stood until it ends (true) or the budget is spent at a resume point: between
        // phases, and inside a phase's loop.
        public bool Advance(WorkBudget budget) {
            while (m_phase != Phase.Ended) {
                if (!Step(budget: budget)) { return false; }
                if ((m_phase != Phase.Ended) && budget.Spent) { return false; }
            }

            return true;
        }
        // Runs the phase under way until it ends and the next is entered (true), or stops at one of its resume points.
        private bool Step(WorkBudget budget) => m_phase switch {
            Phase.Planes => Planes(budget: budget),
            Phase.Corners => Corners(budget: budget),
            Phase.Counted => Counted(budget: budget),
            Phase.Started => Started(budget: budget),
            Phase.Outgoing => Outgoing(budget: budget),
            Phase.Twinned => Twinned(budget: budget),
            Phase.Eligible => Eligible(budget: budget),
            Phase.Grown => Grown(budget: budget),
            Phase.Named => Named(budget: budget),
            Phase.Listed => Listed(budget: budget),
            Phase.Ordered => Ordered(budget: budget),
            Phase.Removed => Removed(budget: budget),
            Phase.Paired => Paired(budget: budget),
            Phase.Sorted => Sorted(budget: budget),
            Phase.Dropped => Dropped(budget: budget),
            Phase.Kept => Kept(budget: budget),
            Phase.Numbered => Numbered(budget: budget),
            Phase.Copied => Copied(budget: budget),
            Phase.Remapped => Remapped(budget: budget),
            _ => true,
        };
        // Enters a phase at the start of its loop.
        private bool Enter(Phase phase) {
            m_phase = phase;
            m_cursor = 0;

            return true;
        }
        // Ends the merge with its mesh.
        private bool End(SdfMesh merged) {
            Merged = merged;

            return Enter(phase: Phase.Ended);
        }

        private bool Planes(WorkBudget budget) {
            var positions = m_positions.Span;
            var normals = m_normals.Span;
            var done = 0;

            while (m_cursor < m_vertices) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var vertex = m_cursor++;

                // Every vertex a region holds carries the region's normal, so its plane coordinates are the region's.
                (m_u[vertex], m_w[vertex]) = Plane(normal: normals[vertex], position: positions[vertex]);
            }

            return Enter(phase: Phase.Corners);
        }
        private bool Corners(WorkBudget budget) {
            var indices = m_indices.Span;
            var done = 0;

            while (m_cursor < indices.Length) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var half = m_cursor++;

                m_corners[half] = ((int)indices[half]);
                m_degree[m_corners[half]]++;
                m_leave[m_corners[half]] = half;
            }
            m_starts = m_scope.Buffer<int>(length: (m_vertices + 1), clear: true);

            return Enter(phase: Phase.Counted);
        }

        // Drops the straight creases' vertices (Merge's creaseTolerance), in passes until one drops none: a drop moves its
        // neighbours' chords, so a vertex refused beside one may be taken after it. Each pass takes the sites in the
        // scattered order Candidates uses, so a run's drops alternate rather than sweep. First each crease site's two copies
        // are paired.
        private bool Paired(WorkBudget budget) {
            var done = 0;

            while (m_cursor < m_vertices) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var vertex = m_cursor++;

                if (m_degree[vertex] == 0) { continue; }

                var site = m_site.Span[vertex];

                if (m_creaseFirst[site] < 0) {
                    m_creaseFirst[site] = vertex;
                } else if (m_creaseSecond[site] == -1) {
                    m_creaseSecond[site] = vertex;
                    m_creaseOrder.Add(item: (Scattered(index: site), site));
                } else {
                    // A third copy is a corner where more than two regions meet: it stays.
                    m_creaseSecond[site] = -2;
                }
            }
            m_scratch = m_scope.Buffer<(uint Order, int Vertex)>(length: m_creaseOrder.Length);
            m_sort = new(count: m_creaseOrder.Length);

            return Enter(phase: Phase.Sorted);
        }
        // No site is listed twice, so the order is total and the stepped sort leaves the one a whole sort does.
        private bool Sorted(WorkBudget budget) {
            if (!m_sort.Advance(budget: budget, items: m_creaseOrder.GetSpan(), scratch: m_scratch.GetSpan())) { return false; }
            m_dropped = false;

            return Enter(phase: Phase.Dropped);
        }
        private bool Dropped(WorkBudget budget) {
            if (!Flip(budget)) { return false; }
            var sites = m_creaseOrder.GetSpan();
            var done = 0;

            while (true) {
                while (m_cursor < sites.Length) {
                    if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: 1)) { return false; }

                    var (_, site) = sites[m_cursor++];

                    if ((m_creaseSecond[site] < 0) || (m_degree[m_creaseFirst[site]] == 0) || (m_degree[m_creaseSecond[site]] == 0)) { continue; }
                    if (DropCrease(first: m_creaseFirst[site], second: m_creaseSecond[site])) {
                        m_creaseSecond[site] = -1;
                        m_dropped = true;
                        if (!Flip(budget)) { return false; }
                    }
                }
                if (!m_dropped) { break; }
                m_dropped = false;
                m_cursor = 0;
            }

            return Removals();
        }
        // Ends the removals: the mesh itself where none removed a triangle, else the build of the merged mesh.
        private bool Removals() {
            if (m_removedTriangles == 0) { return End(merged: m_mesh); }

            var remaining = (m_triangles - m_removedTriangles);

            m_builtIndices = SdfMeshStorage.WritePlane<uint>(m_mesh.Products, 3 * remaining);
            m_builtMaterials = SdfMeshStorage.WritePlane<uint>(m_mesh.Products, m_materials.IsEmpty ? 0 : remaining);
            m_remap = m_scope.Buffer<int>(length: m_vertices);
            m_remap.GetSpan().Fill(value: -1);
            m_at = 0;

            return Enter(phase: Phase.Kept);
        }
        // Drops one crease place held by two vertex copies, each on its own region's outline, when both outlines run on to
        // the same two places and the place lies within the tolerance of their chord (with what earlier drops under the two
        // chords it joins already carry); false, changing nothing, otherwise.
        private bool DropCrease(int first, int second) {
            if (!OpenFan(vertex: first, fan: m_firstRing) || !OpenFan(vertex: second, fan: m_ring)) { return false; }

            var region = m_regionOf[(m_firstRing[0] / 3)];
            var other = m_regionOf[(m_ring[0] / 3)];

            if ((region < 0) || (other < 0) || (region == other) || !InRegion(fan: m_firstRing, region: region) || !InRegion(fan: m_ring, region: other)) { return false; }

            var (start, end) = Ends(fan: m_firstRing);
            var (otherStart, otherEnd) = Ends(fan: m_ring);
            var sites = m_site.Span;

            // Across a crease the two regions run their outlines the opposite ways, so one's start is the other's end.
            if ((sites[start] != sites[otherEnd]) || (sites[end] != sites[otherStart]) || (sites[start] == sites[end])) { return false; }

            var positions = m_positions.Span;
            var placeSite = sites[first];
            var error = (Offset(a: positions[start], b: positions[end], point: positions[first]) +
                MathF.Max(x: ChordError(a: sites[start], b: placeSite), y: ChordError(a: placeSite, b: sites[end])));

            if (!(error <= m_creaseTolerance)) { return false; }

            // Both fans must fill before either is replaced, so a refused one leaves the crease as it was.
            FanPolygon(fan: m_firstRing, polygon: m_firstPolygon, outer: m_firstOuter);
            if (!Triangulate(polygon: m_firstPolygon.GetSpan())) { return false; }
            m_firstEars.Clear();
            m_firstEars.AddRange(m_ears);
            FanPolygon(fan: m_ring, polygon: m_polygon, outer: m_outer);
            if (!Triangulate(polygon: m_polygon.GetSpan())) { return false; }

            Replace(ears: m_firstEars.GetSpan(), outer: m_firstOuter.GetSpan(), polygon: m_firstPolygon.GetSpan(), ring: m_firstRing.GetSpan());
            Replace(ears: m_ears.GetSpan(), outer: m_outer.GetSpan(), polygon: m_polygon.GetSpan(), ring: m_ring.GetSpan());
            m_chordError.Set(PackedIntPair.PackUnordered(a: sites[start], b: sites[end]), error);

            return true;
        }
        // The half-edges leaving a vertex whose triangles fan open about it, counter-clockwise from the one whose edge out
        // of the vertex no triangle shares to the one whose edge into it no triangle shares; false for a closed ring or a
        // vertex whose triangles do not make one fan.
        private bool OpenFan(int vertex, OwnedBuffer<int> fan) {
            var start = m_leave[vertex];
            var steps = 0;

            fan.Clear();
            if ((start < 0) || (m_corners[start] != vertex)) { return false; }
            // Back to the fan's first triangle: the one whose edge out of the vertex has no twin.
            while ((m_twins[start] >= 0) && (steps++ < m_degree[vertex])) { start = Next(half: m_twins[start]); }
            if (m_twins[start] >= 0) { return false; }

            var half = start;

            do {
                fan.Add(item: half);
                half = m_twins[Previous(half: half)];
            } while ((half >= 0) && (fan.Length < m_degree[vertex]));

            return ((half < 0) && (fan.Length == m_degree[vertex]));
        }
        private bool InRegion(OwnedBuffer<int> fan, int region) {
            foreach (var half in fan) {
                if (m_regionOf[(half / 3)] != region) { return false; }
            }

            return true;
        }
        // The outline places either side of an open fan's vertex: the far end of its first triangle's open edge, and the
        // near end of its last triangle's.
        private (int Start, int End) Ends(OwnedBuffer<int> fan) => (m_corners[Next(half: fan[0])], m_corners[Previous(half: fan[^1])]);
        // The polygon an open fan's removal leaves, from its first outline place round to its last, and the half-edge outside
        // each of its edges: the fan's outer edges' twins, and none across the chord that closes it.
        private void FanPolygon(OwnedBuffer<int> fan, OwnedBuffer<int> polygon, OwnedBuffer<int> outer) {
            polygon.Clear();
            outer.Clear();
            foreach (var half in fan) {
                polygon.Add(item: m_corners[Next(half: half)]);
                outer.Add(item: m_twins[Next(half: half)]);
            }
            polygon.Add(item: m_corners[Previous(half: fan[^1])]);
            outer.Add(item: -1);
        }
        private float ChordError(int a, int b) => (m_chordError.TryGetValue(key: PackedIntPair.PackUnordered(a: a, b: b), value: out var error) ? error : 0f);
        // A scattered order of indices (MultiplicativeHash), so a pass over a lattice's vertices visits neighbours far apart.
        private static uint Scattered(int index) => MultiplicativeHash.Of(value: unchecked((uint)index));
        // How far a point lies from the segment a, b, in metres.
        private static float Offset(Vector3 a, Vector3 b, Vector3 point) {
            var along = (b - a);
            var length = along.LengthSquared();
            var share = ((length > 0f) ? Math.Clamp(value: (Vector3.Dot(vector1: (point - a), vector2: along) / length), min: 0f, max: 1f) : 0f);

            return Vector3.Distance(value1: point, value2: (a + (share * along)));
        }

        private static int Next(int half) => (((half % 3) == 2) ? (half - 2) : (half + 1));
        private static int Previous(int half) => (((half % 3) == 0) ? (half + 2) : (half - 1));
        // Each half-edge's twin: the one half-edge running the other way between its two vertices, where exactly one runs
        // each way; -1 at an open or non-manifold edge. Each vertex's outgoing half-edges are counted, started and filled
        // in turn, then each half-edge's twin is read from them.
        private bool Counted(WorkBudget budget) {
            var halves = (3 * m_triangles);
            var done = 0;

            while (m_cursor < halves) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }
                m_starts[(m_corners[m_cursor++] + 1)]++;
            }

            return Enter(phase: Phase.Started);
        }
        private bool Started(WorkBudget budget) {
            var done = 0;

            while (m_cursor < m_vertices) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var vertex = m_cursor++;

                m_starts[(vertex + 1)] += m_starts[vertex];
            }
            m_outgoing = m_scope.Buffer<int>(length: (3 * m_triangles));
            m_filled = m_scope.Buffer<int>(length: m_vertices, clear: true);

            return Enter(phase: Phase.Outgoing);
        }
        private bool Outgoing(WorkBudget budget) {
            var halves = (3 * m_triangles);
            var done = 0;

            while (m_cursor < halves) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var half = m_cursor++;
                var from = m_corners[half];

                m_outgoing[(m_starts[from] + m_filled[from]++)] = half;
            }

            return Enter(phase: Phase.Twinned);
        }
        private bool Twinned(WorkBudget budget) {
            var halves = (3 * m_triangles);
            var done = 0;

            while (m_cursor < halves) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }

                var half = m_cursor++;
                var from = m_corners[half];
                var to = m_corners[Next(half: half)];
                var twin = -1;
                var back = 0;
                var same = 0;

                for (var at = m_starts[to]; (at < m_starts[(to + 1)]); at++) {
                    if (m_corners[Next(half: m_outgoing[at])] == from) {
                        back++;
                        twin = m_outgoing[at];
                    }
                }
                for (var at = m_starts[from]; (at < m_starts[(from + 1)]); at++) {
                    same += ((m_corners[Next(half: m_outgoing[at])] == to) ? 1 : 0);
                }
                m_twins[half] = (((back == 1) && (same == 1) && (from != to)) ? twin : -1);
            }
            m_eligible = m_scope.Buffer<bool>(length: m_triangles);

            return Enter(phase: Phase.Eligible);
        }
        // Grows the regions: from each triangle no region holds yet that may seed one, every triangle reachable across twins
        // that shades as it does and lies on its plane. The merge ends with the mesh itself when no region holds two
        // triangles. First each triangle's eligibility is read.
        private bool Eligible(WorkBudget budget) {
            var normals = m_normals.Span;
            var members = m_mesh.VertexMembers.Span;
            var done = 0;

            while (m_cursor < m_triangles) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var triangle = m_cursor++;
                var (a, b, c) = (m_corners[(3 * triangle)], m_corners[((3 * triangle) + 1)], m_corners[((3 * triangle) + 2)]);

                m_eligible[triangle] = (
                    Same(first: normals[a], second: normals[b]) &&
                    Same(first: normals[a], second: normals[c]) &&
                    (normals[a] != Vector3.Zero) &&
                    (members.IsEmpty || ((members[a] == members[b]) && (members[a] == members[c]))) &&
                    (m_mesh.Influences.IsEmpty || ((m_mesh.Influences.Span[a] == m_mesh.Influences.Span[b]) && (m_mesh.Influences.Span[a] == m_mesh.Influences.Span[c]))) &&
                    (Orient(a: a, b: b, c: c) > 0)
                );
            }
            m_regionOf.GetSpan().Fill(value: -1);

            return Enter(phase: Phase.Grown);
        }
        // Each step takes the growing region's next front triangle, or, with none left, seeds the next region.
        private bool Grown(WorkBudget budget) {
            var positions = m_positions.Span;
            var normals = m_normals.Span;
            var materials = m_materials.Span;
            var members = m_mesh.VertexMembers.Span;
            var done = 0;

            while (true) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }
                if (m_front.TryDequeue(result: out var triangle)) {
                    m_size++;
                    for (var corner = 0; (corner < 3); corner++) {
                        var twin = m_twins[((3 * triangle) + corner)];

                        if (twin < 0) { continue; }

                        var other = (twin / 3);

                        if (
                            !m_eligible[other] ||
                            (m_regionOf[other] >= 0) ||
                            ((materials.IsEmpty ? 0u : materials[other]) != m_material) ||
                            (!members.IsEmpty && (members[m_corners[(3 * other)]] != m_member)) ||
                            (!m_mesh.Influences.IsEmpty && (m_mesh.Influences.Span[m_corners[(3 * other)]] != m_mesh.Influences.Span[m_corners[(3 * m_seed)]])) ||
                            !Same(first: normals[m_corners[(3 * other)]], second: m_plane.Normal) ||
                            !OnPlane(plane: m_plane, positions: positions, triangle: other)
                        ) { continue; }
                        m_regionOf[other] = m_region;
                        m_front.Enqueue(item: other);
                    }
                    continue;
                }
                if (m_growing) {
                    m_any |= (m_size > 1);
                    m_growing = false;
                }
                if (m_cursor >= m_triangles) { break; }

                var seed = m_cursor++;

                if (!m_eligible[seed] || (m_regionOf[seed] >= 0)) { continue; }

                var anchor = positions[m_corners[(3 * seed)]];
                var normal = normals[m_corners[(3 * seed)]];
                var plane = new Plane3(Normal: normal, Offset: VectorFunctions.DotWide(first: normal, second: anchor), Scale: Math.Max(val1: 1.0, val2: Largest(point: anchor)));

                if (!OnPlane(plane: plane, positions: positions, triangle: seed)) { continue; }

                m_region = m_regions++;
                m_plane = plane;
                m_material = (materials.IsEmpty ? 0u : materials[seed]);
                m_member = (members.IsEmpty ? SdfMesh.NoMember : members[m_corners[(3 * seed)]]);
                m_seed = seed;
                m_size = 0;
                m_growing = true;
                m_regionOf[seed] = m_region;
                m_front.Enqueue(item: seed);
            }
            if (!m_any) { return End(merged: m_mesh); }
            m_named = m_scope.Buffer<int>(length: m_vertices);
            m_namedRegion = m_scope.Buffer<int>(length: m_vertices);
            m_candidates = m_scope.RentList<(uint Order, int Vertex)>(capacity: (m_vertices / 2));
            m_named.GetSpan().Fill(value: None);

            return Enter(phase: Phase.Named);
        }
        private bool OnPlane(Plane3 plane, ReadOnlySpan<Vector3> positions, int triangle) {
            for (var corner = 0; (corner < 3); corner++) {
                var point = positions[m_corners[((3 * triangle) + corner)]];
                var distance = (VectorFunctions.DotWide(first: plane.Normal, second: point) - plane.Offset);

                if (!(Math.Abs(value: distance) <= (PlaneTolerance * Math.Max(val1: plane.Scale, val2: Largest(point: point))))) { return false; }
            }

            return true;
        }
        // The vertices a removal may take, each the one vertex one region's triangles name at its place, no triangle outside
        // that region naming the place, keyed by a scattered order: each site's naming vertex is read from the half-edges,
        // then the candidates are listed site by site.
        private bool Named(WorkBudget budget) {
            var site = m_site.Span;
            var halves = (3 * m_triangles);
            var done = 0;

            while (m_cursor < halves) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var half = m_cursor++;
                var vertex = m_corners[half];
                var place = site[vertex];
                var own = m_regionOf[(half / 3)];

                if ((own < 0) || ((m_named[place] != None) && ((m_named[place] != vertex) || (m_namedRegion[place] != own)))) {
                    m_named[place] = Blocked;
                } else if (m_named[place] == None) {
                    m_named[place] = vertex;
                    m_namedRegion[place] = own;
                }
            }

            return Enter(phase: Phase.Listed);
        }
        private bool Listed(WorkBudget budget) {
            var done = 0;

            while (m_cursor < m_vertices) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var site = m_cursor++;

                if ((m_named[site] >= 0) && (m_mesh.Influences.IsEmpty || !m_mesh.Influences.Span[m_named[site]].Blended)) { m_candidates.Add(item: (Scattered(index: m_named[site]), m_named[site])); }
            }
            m_scratch = m_scope.Buffer<(uint Order, int Vertex)>(length: m_candidates.Length);
            m_sort = new(count: m_candidates.Length);

            return Enter(phase: Phase.Ordered);
        }
        // The vertices are taken in a scattered order, so the holes removals leave stay a few vertices wide: in lattice order
        // each removal widens the last one's hole, and its ears and flips grow with it. No two candidates share a vertex, so
        // the order is total and the stepped sort leaves the one a whole sort does.
        private bool Ordered(WorkBudget budget) {
            if (!m_sort.Advance(budget: budget, items: m_candidates.GetSpan(), scratch: m_scratch.GetSpan())) { return false; }

            return Enter(phase: Phase.Removed);
        }
        private bool Removed(WorkBudget budget) {
            if (!Flip(budget)) { return false; }
            var candidates = m_candidates.GetSpan();
            var done = 0;

            while (m_cursor < candidates.Length) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: 1)) { return false; }
                Remove(vertex: candidates[m_cursor++].Vertex);
                if (!Flip(budget)) { return false; }
            }
            if (!(m_creaseTolerance > 0f)) { return Removals(); }
            m_creaseFirst = m_scope.Buffer<int>(length: m_vertices);
            m_creaseSecond = m_scope.Buffer<int>(length: m_vertices);
            m_creaseOrder = m_scope.RentList<(uint Order, int Site)>(capacity: (m_vertices / 4));
            m_creaseFirst.GetSpan().Fill(value: -1);
            m_creaseSecond.GetSpan().Fill(value: -1);

            return Enter(phase: Phase.Paired);
        }
        // The half-edges leaving a vertex, counter-clockwise about it, when its triangles close one ring about it.
        private bool Ring(int vertex, OwnedBuffer<int> ring) {
            var start = m_leave[vertex];
            var half = start;

            ring.Clear();
            do {
                ring.Add(item: half);
                half = m_twins[Previous(half: half)];
            } while ((half >= 0) && (half != start) && (ring.Length < m_degree[vertex]));

            return ((half == start) && (ring.Length == m_degree[vertex]) && (m_corners[start] == vertex));
        }
        // Removes a vertex whose triangles close a ring about it, filling the hole with the ears of the polygon about it.
        private void Remove(int vertex) {
            if (!Ring(ring: m_ring, vertex: vertex) || !Turns(ring: m_ring, vertex: vertex)) { return; }

            m_polygon.Clear();
            m_outer.Clear();
            foreach (var half in m_ring) {
                m_polygon.Add(item: m_corners[Next(half: half)]);
                m_outer.Add(item: m_twins[Next(half: half)]);
            }
            if (!Triangulate(polygon: m_polygon.GetSpan())) { return; }
            Replace(ears: m_ears.GetSpan(), outer: m_outer.GetSpan(), polygon: m_polygon.GetSpan(), ring: m_ring.GetSpan());
        }
        // Whether a ring's triangles turn once about its vertex in their plane: a ring that winds twice is no hole to fill.
        private bool Turns(OwnedBuffer<int> ring, int vertex) {
            var angle = 0.0;

            var (cu, cw) = (((double)m_u[vertex]), ((double)m_w[vertex]));

            foreach (var half in ring) {
                var b = m_corners[Next(half: half)];
                var c = m_corners[Previous(half: half)];

                var (bu, bw) = ((m_u[b] - cu), (m_w[b] - cw));
                var (du, dw) = ((m_u[c] - cu), (m_w[c] - cw));

                angle += Math.Atan2(x: ((bu * du) + (bw * dw)), y: ((bu * dw) - (bw * du)));
            }

            return (Math.Abs(value: (angle - (2.0 * Math.PI))) < 1.0);
        }
        // Ear-clips a simple polygon wound counter-clockwise in its plane into m_ears (positions in the polygon), each ear
        // wound counter-clockwise and holding no other vertex of the polygon, on its edges included. False when no such ear
        // remains.
        private bool Triangulate(ReadOnlySpan<int> polygon) {
            var count = polygon.Length;

            m_ears.Clear();
            if (m_previous.Length < count) {
                m_previous.Resize(2 * count, clear: false, preserve: false);
                m_following.Resize(2 * count, clear: false, preserve: false);
            }
            for (var at = 0; (at < count); at++) {
                m_previous[at] = (((at + count) - 1) % count);
                m_following[at] = ((at + 1) % count);
            }

            var remaining = count;
            var ear = 0;

            while (remaining > 3) {
                var found = false;

                for (var tried = 0; (tried < remaining); tried++) {
                    var (before, after) = (m_previous[ear], m_following[ear]);

                    if (Orient(a: polygon[before], b: polygon[ear], c: polygon[after]) > 0) {
                        var clear = true;

                        var (a, b, c) = (polygon[before], polygon[ear], polygon[after]);
                        var (lowU, highU) = (MathF.Min(x: m_u[a], y: MathF.Min(x: m_u[b], y: m_u[c])), MathF.Max(x: m_u[a], y: MathF.Max(x: m_u[b], y: m_u[c])));
                        var (lowW, highW) = (MathF.Min(x: m_w[a], y: MathF.Min(x: m_w[b], y: m_w[c])), MathF.Max(x: m_w[a], y: MathF.Max(x: m_w[b], y: m_w[c])));

                        for (var other = m_following[after]; (other != before); other = m_following[other]) {
                            var point = polygon[other];

                            // A vertex outside the ear's box lies outside the ear.
                            if ((m_u[point] < lowU) || (m_u[point] > highU) || (m_w[point] < lowW) || (m_w[point] > highW)) { continue; }
                            if (Holds(a: a, b: b, c: c, point: point)) {
                                clear = false;
                                break;
                            }
                        }
                        if (clear) {
                            m_ears.Add(item: (before, ear, after));
                            m_following[before] = after;
                            m_previous[after] = before;
                            remaining--;
                            ear = after;
                            found = true;
                            break;
                        }
                    }
                    ear = m_following[ear];
                }
                if (!found) { return false; }
            }

            var (last, next) = (m_previous[ear], m_following[ear]);

            if (Orient(a: polygon[last], b: polygon[ear], c: polygon[next]) <= 0) { return false; }
            m_ears.Add(item: (last, ear, next));

            return true;
        }
        // Whether a point lies in the closed triangle a, b, c, its edges and corners included.
        private bool Holds(int a, int b, int c, int point) =>
            ((Orient(a: a, b: b, c: point) >= 0) && (Orient(a: b, b: c, c: point) >= 0) && (Orient(a: c, b: a, c: point) >= 0));
        // Fills a vertex's ring with the ears over the polygon about it.
        private void Replace(ReadOnlySpan<int> ring, ReadOnlySpan<int> outer, ReadOnlySpan<int> polygon, ReadOnlySpan<(int A, int B, int C)> ears) {
            var count = polygon.Length;

            foreach (var half in ring) {
                var triangle = (half / 3);

                m_alive[triangle] = false;
                for (var corner = 0; (corner < 3); corner++) {
                    m_degree[m_corners[((3 * triangle) + corner)]]--;
                }
            }

            // The ears replay in the order they were clipped: each polygon edge still standing, from a position to the one
            // following it, holds the half-edge outside it (the twin of the ring's outer edge, or the far side of a diagonal
            // an earlier ear cut), which the ear that takes it links.
            if (m_outside.Length < count) { m_outside.Resize(2 * count, clear: false, preserve: false); }

            var outside = m_outside.AsSpan(length: count, start: 0);

            outer.CopyTo(destination: outside);
            // A hole takes two triangles fewer than its ring held, so each ear takes the place of one of the ring's triangles
            // in the region, and the two places left over stay dead.
            for (var at = 0; (at < ears.Length); at++) {
                var (a, b, c) = ears[at];
                var triangle = (ring[at] / 3);

                Fill(a: polygon[a], b: polygon[b], c: polygon[c], triangle: triangle);
                Link(half: (3 * triangle), twin: outside[a]);
                Link(half: ((3 * triangle) + 1), twin: outside[b]);
                if (at == (ears.Length - 1)) {
                    Link(half: ((3 * triangle) + 2), twin: outside[c]);
                } else {
                    m_twins[((3 * triangle) + 2)] = -1;
                    outside[a] = ((3 * triangle) + 2);
                }
                m_flips.Push(item: (3 * triangle));
                m_flips.Push(item: ((3 * triangle) + 1));
                m_flips.Push(item: ((3 * triangle) + 2));
            }
            m_removedTriangles += (ring.Length - ears.Length);
        }
        private void Fill(int triangle, int a, int b, int c) {
            m_corners[(3 * triangle)] = a;
            m_corners[((3 * triangle) + 1)] = b;
            m_corners[((3 * triangle) + 2)] = c;
            m_alive[triangle] = true;
            for (var corner = 0; (corner < 3); corner++) {
                m_degree[m_corners[((3 * triangle) + corner)]]++;
                m_leave[m_corners[((3 * triangle) + corner)]] = ((3 * triangle) + corner);
            }
        }
        // Flips the queued edges toward the region's Delaunay triangulation: an edge between two alive triangles of one region
        // whose far vertex lies certainly inside the near triangle's circumcircle, where the flipped pair winds as they did.
        // A replacement can trigger a cascade of edge flips. Keep the same stack between steps and
        // settle it before examining the next removal, including after the last candidate in a pass.
        private bool Flip(WorkBudget budget) {
            var done = 0;
            while (m_flips.TryPop(result: out var half)) {
                if (++done == 32) {
                    if (budget.Spent) { m_flips.Push(half); return false; }
                    done = 0;
                }
                var twin = m_twins[half];

                if ((twin < 0) || !m_alive[(half / 3)] || !m_alive[(twin / 3)] || (m_regionOf[(half / 3)] != m_regionOf[(twin / 3)])) { continue; }

                var a = m_corners[half];
                var b = m_corners[Next(half: half)];
                var c = m_corners[Previous(half: half)];
                var d = m_corners[Previous(half: twin)];

                if (!InCircle(a: a, b: b, c: c, d: d) || (Orient(a: a, b: d, c: c) <= 0) || (Orient(a: d, b: b, c: c) <= 0)) { continue; }

                var bc = m_twins[Next(half: half)];
                var ca = m_twins[Previous(half: half)];
                var ad = m_twins[Next(half: twin)];
                var db = m_twins[Previous(half: twin)];

                var (p, q) = ((3 * (half / 3)), (3 * (twin / 3)));

                m_corners[p] = a;
                m_corners[(p + 1)] = d;
                m_corners[(p + 2)] = c;
                m_corners[q] = d;
                m_corners[(q + 1)] = b;
                m_corners[(q + 2)] = c;
                Link(half: p, twin: ad);
                Link(half: (p + 1), twin: (q + 2));
                Link(half: (p + 2), twin: ca);
                Link(half: q, twin: db);
                Link(half: (q + 1), twin: bc);
                m_degree[a]--;
                m_degree[b]--;
                m_degree[c]++;
                m_degree[d]++;
                m_leave[a] = p;
                m_leave[d] = (p + 1);
                m_leave[c] = (p + 2);
                m_leave[b] = (q + 1);
                m_flips.Push(item: p);
                m_flips.Push(item: (p + 2));
                m_flips.Push(item: q);
                m_flips.Push(item: (q + 1));
            }
            return true;
        }
        private void Link(int half, int twin) {
            m_twins[half] = twin;
            if (twin >= 0) { m_twins[twin] = half; }
        }
        // The merged mesh: the triangles alive in the pool, each in the place of a triangle its region held (so with that
        // triangle's material), in the pool's order, and the vertices they name, in theirs. The alive triangles are kept,
        // the vertices they name numbered, then copied, and the kept indices remapped to the new numbers.
        private bool Kept(WorkBudget budget) {
            var materials = m_materials.Span;
            var indices = m_builtIndices.Span;
            var triangleMaterials = m_builtMaterials.Span;
            var done = 0;

            while (m_cursor < m_triangles) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var triangle = m_cursor++;

                if (!m_alive[triangle]) { continue; }
                if (!materials.IsEmpty) { triangleMaterials[m_at] = materials[triangle]; }
                for (var corner = 0; (corner < 3); corner++) {
                    indices[((3 * m_at) + corner)] = ((uint)m_corners[((3 * triangle) + corner)]);
                    m_remap[m_corners[((3 * triangle) + corner)]] = 0;
                }
                m_at++;
            }
            m_kept = 0;

            return Enter(phase: Phase.Numbered);
        }
        private bool Numbered(WorkBudget budget) {
            var done = 0;

            while (m_cursor < m_vertices) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var vertex = m_cursor++;

                if (m_remap[vertex] == 0) { m_remap[vertex] = m_kept++; }
            }
            m_keptSites = SdfMeshStorage.WritePlane<int>(m_mesh.Products, m_kept);
            m_firstKept = m_scope.Buffer<int>(length: m_vertices);
            m_firstKept.GetSpan().Fill(value: -1);
            m_keptPositions = SdfMeshStorage.WritePlane<Vector3>(m_mesh.Products, m_kept);
            m_keptNormals = SdfMeshStorage.WritePlane<Vector3>(m_mesh.Products, m_kept);
            m_keptMembers = SdfMeshStorage.WritePlane<byte>(m_mesh.Products, m_mesh.VertexMembers.IsEmpty ? 0 : m_kept);
            m_keptInfluences = SdfMeshStorage.WritePlane<SdfMeshInfluence>(m_mesh.Products, m_mesh.Influences.IsEmpty ? 0 : m_kept);

            return Enter(phase: Phase.Copied);
        }
        private bool Copied(WorkBudget budget) {
            var positions = m_positions.Span;
            var normals = m_normals.Span;
            var members = m_mesh.VertexMembers.Span;
            var sites = m_site.Span;
            var keptSites = m_keptSites.Span;
            var keptPositions = m_keptPositions.Span;
            var keptNormals = m_keptNormals.Span;
            var keptMembers = m_keptMembers.Span;
            var keptInfluences = m_keptInfluences.Span;
            var done = 0;

            while (m_cursor < m_vertices) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var vertex = m_cursor++;

                if (m_remap[vertex] < 0) { continue; }
                ref var site = ref m_firstKept[sites[vertex]];
                if (site < 0) { site = m_remap[vertex]; }
                keptSites[m_remap[vertex]] = site;
                keptPositions[m_remap[vertex]] = positions[vertex];
                keptNormals[m_remap[vertex]] = normals[vertex];
                if (!members.IsEmpty) { keptMembers[m_remap[vertex]] = members[vertex]; }
                if (keptInfluences.Length > 0) { keptInfluences[m_remap[vertex]] = m_mesh.Influences.Span[vertex]; }
            }

            return Enter(phase: Phase.Remapped);
        }
        private SdfMesh.Construction? m_check;

        private bool Remapped(WorkBudget budget) {
            var indices = m_builtIndices.Span;
            var done = 0;

            while (m_cursor < indices.Length) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var index = m_cursor++;

                indices[index] = ((uint)m_remap[((int)indices[index])]);
            }

            m_check ??= new SdfMesh.Construction(indices: m_builtIndices, members: m_mesh.Members, normals: m_keptNormals, positions: m_keptPositions, triangleMaterials: m_builtMaterials, vertexMembers: m_keptMembers, influences: m_keptInfluences);
            if (!m_check.Advance(budget)) { return false; }
            // A removed interior vertex can set a bound by a few ulps. Fitting the grid
            // again would move every code and could join two retained sites on a crease.
            return End(merged: new SdfMesh(m_check) {
                Products = m_mesh.Products, BakeCell = m_mesh.BakeCell, BakedSites = m_keptSites, VertexGrid = m_mesh.VertexGrid,
            });
        }
        private int Orient(int a, int b, int c) => SdfMeshPlanarMerge.Orient(ax: m_u[a], ay: m_w[a], bx: m_u[b], by: m_w[b], cx: m_u[c], cy: m_w[c]);
        private bool InCircle(int a, int b, int c, int d) => SdfMeshPlanarMerge.InCircle(ax: m_u[a], ay: m_w[a], bx: m_u[b], by: m_w[b], cx: m_u[c], cy: m_w[c], dx: m_u[d], dy: m_w[d]);
    }
    // A region's plane: its normal, the normal's dot product with the region's first vertex, and the larger of a metre and
    // that vertex's largest coordinate, which scales the tolerance.
    private readonly record struct Plane3(Vector3 Normal, double Offset, double Scale);

    // A point's coordinates in the plane its normal faces: the normal's largest axis dropped and the other two in the order
    // whose cross product points along the normal, so a triangle facing along it winds counter-clockwise.
    private static (float U, float W) Plane(Vector3 normal, Vector3 position) {
        var (x, y, z) = (MathF.Abs(x: normal.X), MathF.Abs(x: normal.Y), MathF.Abs(x: normal.Z));

        if ((z >= x) && (z >= y)) { return ((normal.Z >= 0f) ? (position.X, position.Y) : (position.Y, position.X)); }
        if (x >= y) { return ((normal.X >= 0f) ? (position.Y, position.Z) : (position.Z, position.Y)); }

        return ((normal.Y >= 0f) ? (position.Z, position.X) : (position.X, position.Z));
    }
    // The point nearest a point on the line two planes (unit normal, offset) meet on: the point less the combination of the
    // two normals that cancels its offset from each. Null where the planes turn by less than the angle whose cosine is
    // `parallel` (a small change to either moves their line far), or the line lies farther than `reach` from the point.
    private static Vector3? Crease((Vector3 Normal, double Offset) first, (Vector3 Normal, double Offset) second, Vector3 point, float parallel, float reach) {
        var cosine = VectorFunctions.DotWide(first: first.Normal, second: second.Normal);

        if (!(Math.Abs(value: cosine) < parallel)) { return null; }

        var determinant = (1.0 - (cosine * cosine));
        var (a, b) = ((VectorFunctions.DotWide(first: first.Normal, second: point) - first.Offset), (VectorFunctions.DotWide(first: second.Normal, second: point) - second.Offset));
        var (along, across) = (((a - (cosine * b)) / determinant), ((b - (cosine * a)) / determinant));
        var meet = new Vector3(
            x: ((float)((point.X - (along * first.Normal.X)) - (across * second.Normal.X))),
            y: ((float)((point.Y - (along * first.Normal.Y)) - (across * second.Normal.Y))),
            z: ((float)((point.Z - (along * first.Normal.Z)) - (across * second.Normal.Z)))
        );

        return ((Vector3.Distance(value1: meet, value2: point) <= reach) ? meet : null);
    }
    private static double Largest(Vector3 point) => Math.Max(val1: Math.Abs(value: point.X), val2: Math.Max(val1: Math.Abs(value: point.Y), val2: Math.Abs(value: point.Z)));
    private static bool Same(Vector3 first, Vector3 second) =>
        ((BitConverter.SingleToUInt32Bits(value: first.X) == BitConverter.SingleToUInt32Bits(value: second.X)) &&
        (BitConverter.SingleToUInt32Bits(value: first.Y) == BitConverter.SingleToUInt32Bits(value: second.Y)) &&
        (BitConverter.SingleToUInt32Bits(value: first.Z) == BitConverter.SingleToUInt32Bits(value: second.Z)));

    // The unit roundoff of a double, and Shewchuk's first error bounds for the orientation and circle determinants
    // ("Adaptive Precision Floating-Point Arithmetic and Fast Robust Geometric Predicates", 1997).
    private const double Epsilon = 1.1102230246251565E-16;
    private const double CircleBound = ((10.0 + (96.0 * Epsilon)) * Epsilon);
    private const double OrientBound = ((3.0 + (16.0 * Epsilon)) * Epsilon);

    /// <summary>Returns the exact sign of the orientation of three points with float coordinates.</summary>
    /// <param name="ax">The first point's first coordinate.</param>
    /// <param name="ay">The first point's second coordinate.</param>
    /// <param name="bx">The second point's first coordinate.</param>
    /// <param name="by">The second point's second coordinate.</param>
    /// <param name="cx">The third point's first coordinate.</param>
    /// <param name="cy">The third point's second coordinate.</param>
    /// <returns>1 when the points wind counter-clockwise, -1 when they wind clockwise, 0 when they are collinear.</returns>
    public static int Orient(float ax, float ay, float bx, float by, float cx, float cy) {
        var left = ((((double)ax) - cx) * (((double)by) - cy));
        var right = ((((double)ay) - cy) * (((double)bx) - cx));
        var determinant = (left - right);
        double sum;

        // A product of two rounded differences keeps its exact sign, so a determinant whose terms cannot cancel is exact in
        // sign; one whose terms can is certain past the bound, and is otherwise decided exactly.
        if (left > 0.0) {
            if (right <= 0.0) { return Math.Sign(value: determinant); }
            sum = (left + right);
        } else if (left < 0.0) {
            if (right >= 0.0) { return Math.Sign(value: determinant); }
            sum = (-left - right);
        } else {
            return Math.Sign(value: determinant);
        }
        if (Math.Abs(value: determinant) >= (OrientBound * sum)) { return Math.Sign(value: determinant); }

        return ExactOrient(ax: ax, ay: ay, bx: bx, by: by, cx: cx, cy: cy);
    }

    // Whether d lies certainly inside the circle through a, b and c, which wind counter-clockwise; false where rounding
    // leaves it in doubt, cocircular points included.
    private static bool InCircle(float ax, float ay, float bx, float by, float cx, float cy, float dx, float dy) {
        var (adx, ady) = ((((double)ax) - dx), (((double)ay) - dy));
        var (bdx, bdy) = ((((double)bx) - dx), (((double)by) - dy));
        var (cdx, cdy) = ((((double)cx) - dx), (((double)cy) - dy));
        var (bdxcdy, cdxbdy) = ((bdx * cdy), (cdx * bdy));
        var (cdxady, adxcdy) = ((cdx * ady), (adx * cdy));
        var (adxbdy, bdxady) = ((adx * bdy), (bdx * ady));
        var alift = ((adx * adx) + (ady * ady));
        var blift = ((bdx * bdx) + (bdy * bdy));
        var clift = ((cdx * cdx) + (cdy * cdy));
        var determinant = (((alift * (bdxcdy - cdxbdy)) + (blift * (cdxady - adxcdy))) + (clift * (adxbdy - bdxady)));
        var permanent = ((((Math.Abs(value: bdxcdy) + Math.Abs(value: cdxbdy)) * alift) + ((Math.Abs(value: cdxady) + Math.Abs(value: adxcdy)) * blift)) + ((Math.Abs(value: adxbdy) + Math.Abs(value: bdxady)) * clift));

        return (determinant > (CircleBound * permanent));
    }
    // The orientation's sign in whole numbers: each float a multiple of the six's smallest unit, in a 128-bit integer where
    // their span allows and an arbitrary one otherwise.
    private static int ExactOrient(float ax, float ay, float bx, float by, float cx, float cy) {
        Span<float> values = [ax, ay, bx, by, cx, cy];
        Span<long> mantissas = stackalloc long[6];
        Span<int> exponents = stackalloc int[6];
        var lowest = int.MaxValue;
        var highest = int.MinValue;

        for (var at = 0; (at < 6); at++) {
            (mantissas[at], exponents[at]) = Decompose(value: values[at]);
            if (mantissas[at] == 0) { continue; }
            lowest = Math.Min(val1: lowest, val2: exponents[at]);
            highest = Math.Max(val1: highest, val2: (exponents[at] + (64 - BitOperations.LeadingZeroCount(value: ((ulong)Math.Abs(value: mantissas[at]))))));
        }
        if (lowest == int.MaxValue) { return 0; }
        if ((highest - lowest) <= 61) {
            Span<Int128> scaled = stackalloc Int128[6];

            for (var at = 0; (at < 6); at++) {
                scaled[at] = (((Int128)mantissas[at]) << (exponents[at] - lowest));
            }

            return Int128.Sign(value: (((scaled[0] - scaled[4]) * (scaled[3] - scaled[5])) - ((scaled[1] - scaled[5]) * (scaled[2] - scaled[4]))));
        }

        var large = new BigInteger[6];

        for (var at = 0; (at < 6); at++) {
            large[at] = (new BigInteger(value: mantissas[at]) << (exponents[at] - lowest));
        }

        return (((large[0] - large[4]) * (large[3] - large[5])) - ((large[1] - large[5]) * (large[2] - large[4]))).Sign;
    }
    // A finite float as an odd signed whole number times a power of two, or zero.
    private static (long Mantissa, int Exponent) Decompose(float value) {
        var bits = BitConverter.SingleToUInt32Bits(value: value);
        var field = ((int)((bits >> 23) & 0xFFu));
        long mantissa = bits & 0x7FFFFFu;
        var exponent = -149;

        if (field != 0) {
            mantissa |= 0x800000L;
            exponent = (field - 150);
        }
        if (mantissa == 0) { return (0, 0); }

        var zeros = BitOperations.TrailingZeroCount(value: mantissa);

        return ((((bits >> 31) != 0u) ? -(mantissa >> zeros) : (mantissa >> zeros)), (exponent + zeros));
    }
}
