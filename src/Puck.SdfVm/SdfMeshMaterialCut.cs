using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;

namespace Puck.SdfVm;

/// <summary>
/// Places a contour's material boundaries on its surface (<see cref="SdfMeshPathBake"/>): the field's material is sampled
/// where a hit would read it, at points lifted a little off the surface, in rounds a bake dispatches as points lattices.
/// <para>The first round samples each quad's four quarter centres and each vertex. A quad whose vertices all report one
/// material keeps the quarter rule: one quad of that material when its quarters agree, its four quarters each of its own
/// material otherwise, which keeps a feature thinner than a cell that no vertex sees (a painted iris). A quad whose
/// vertices disagree is cut instead: each mesh edge of its two triangles whose ends disagree is searched by bisection over
/// <see cref="Rounds"/> more rounds for the point its material changes, and each triangle splits along the line between the
/// points on its edges, so a boundary follows its true place to a thirty-second of an edge rather than stepping in half
/// cells. An edge's point is shared by both triangles across it, so the boundary is one unbroken line.</para>
/// <para>A quartered quad puts a vertex at the middle of each of its edges, and the triangle across such an edge splits
/// at the same middle, so no mesh edge ends at a vertex inside another triangle's edge: the mesh holds no T-junction at a
/// quartered edge, whichever of its neighbours is cut.</para>
/// <para>A crease splits a vertex into copies at one place with their own normals (<see cref="SdfContour.SplitAtCreases"/>).
/// The copies are one site: the site's material is sampled once, along the normal of the vertex the contour placed, and an
/// edge between two sites is searched once, whichever copies its triangles name, so the faces either side of a crease cut
/// a boundary at one point and leave no crack between them.</para>
/// <para>Each operation that runs long on a large contour has a resumable form, work a bake stage on the job pool runs in
/// bounded units (<see cref="IResumableWork"/>): a round's points (<see cref="BeginPoints"/>), its answer
/// (<see cref="BeginAnswer"/>) and the mesh's build (<see cref="BeginBuild"/>). Each keeps its cursor and partial outputs
/// between units and reads its budget between its phases and every stride of its loops' items, and its outputs are bit
/// for bit those of the one-shot call (<see cref="Points"/>, <see cref="Answer"/>, <see cref="Build"/>), which runs the same
/// steps unbounded. The weld of the contour's vertices into sites runs in the steps of whichever operation comes first, and
/// the next resumes it where one dropped it. One operation runs at a time; an answer dropped unfinished leaves the cut fit
/// only to be disposed, while a writing of points or a build dropped unfinished leaves it whole.</para>
/// </summary>
internal sealed class SdfMeshMaterialCut : IDisposable {
    /// <summary>The bisection rounds after the first: each halves the interval a boundary lies in along its edge.</summary>
    public const int Rounds = 4;
    /// <summary>The most triangles <see cref="Build"/> meshes one contour quad to: a cut quad takes at most six triangles to
    /// each of its two halves, and a triangle holding quartered edges splits once at each of at most three.</summary>
    public const int MaxTrianglesPerQuad = 48;
    /// <summary>The most vertices <see cref="Build"/> adds beyond the contour's own for each contour quad: a cut half's seven
    /// boundary and centre points, and the middles of the at most three edges each of its triangles splits at.</summary>
    public const int MaxVerticesPerQuad = 64;

    // The offset, in metres, outside the surface a material point lies, where a field hit would be accepted.
    private const float Lift = 0.0005f;
    // How far along an edge from a crease vertex, as a share of the edge, a boundary is taken to lie at the vertex
    // (Boundary): the two rounds next to it.
    private const float CreaseReach = 0.25f;
    // The items a resumable operation runs between readings of its budget (WorkBudget.Spent): a vertex's weld, a point,
    // a material taken, a mesh vertex or a triangle's split costs tens to hundreds of nanoseconds and a reading tens, so a
    // stride stays a small share of a unit's bound and its reading a small share of the stride.
    private const int ItemsPerCheck = 256;
    // The quads the build meshes between readings of its budget: a cut quad costs microseconds, up to
    // MaxTrianglesPerQuad triangles about the vertices it adds.
    private const int QuadsPerCheck = 32;
    // The elements the build copies into one of the mesh's planes between readings of its budget: tens of microseconds of
    // memory traffic.
    private const int CopyElements = (1 << 16);

    private readonly SdfContour m_contour;
    private readonly int? m_uniform;
    internal (SdfFieldEvaluator Field, float Cell)? SeamField { get; init; }
    // The cut's state that stands across rounds is native storage charged to one owner, which Dispose releases.
    private readonly RentedScope m_scope;
    // Each vertex's site: the first vertex at its place, which the crease copies appended after it share.
    private readonly OwnedBuffer<int> m_site;
    // The site at each contour vertex's position, which a vertex the cut adds at that position (a boundary point that
    // lands on an end) answers to as well.
    private readonly SdfMeshWeld m_siteAt;

    private readonly OwnedBuffer<int> m_quarters;
    private readonly OwnedBuffer<int> m_vertices;

    // The edges searched, keyed by their two sites (lower first, packed by EdgeKey), each with the interval its boundary
    // lies in, as a fraction of the way from the lower site, and the material of that site.
    // A quartered side has the same material at both endpoints. It can share this index with searched
    // edges, whose endpoints always disagree. This also counts a common midpoint just once.
    private const int QuarterEdge = -1;
    private readonly OwnedLongMap<int> m_edgeOf;
    private readonly OwnedBuffer<(int Low, int High)> m_edges;

    private readonly OwnedBuffer<float> m_from;
    private readonly OwnedBuffer<float> m_to;
    private int m_round = -1;
    // The contour vertices welded into sites so far (Weld), in vertex order.
    private int m_welded;

    /// <summary>Initializes a new instance of the <see cref="SdfMeshMaterialCut"/> class. It allocates the cut's storage
    /// only: the weld of the contour's vertices into sites runs in the steps of the first operation.</summary>
    /// <param name="contour">The contour, split at its creases, in the frame its group bakes in.</param>
    /// <param name="uniform">The one material every point of the group's field reads
    /// (<see cref="SdfMeshGeometryBuilder.MaterialsClosed"/> over a single material), whose cut samples no point and meshes
    /// every quad whole in it; <see langword="null"/> to sample the field's materials.</param>
    /// <param name="owner">The workspace owner charged for the cut's working storage, or <see langword="null"/> for none.</param>
    /// <param name="allocator">The native allocator the working storage comes from, so a background bake's scratch never
    /// reaches the collector, or <see langword="null"/> for the process's.</param>
    public SdfMeshMaterialCut(SdfContour contour, int? uniform = null, IAllocationObserver? owner = null, IAllocator? allocator = null) {
        m_contour = contour;
        m_scope = new RentedScope(allocator: allocator, owner: owner);
        try {
            m_siteAt = new SdfMeshWeld(capacity: contour.VertexCount, allocator: allocator, owner: owner);
            m_site = m_scope.Buffer<int>(length: contour.VertexCount);
            m_quarters = m_scope.RentList<int>();
            m_vertices = m_scope.RentList<int>();
            m_edgeOf = m_scope.LongMap<int>();
            m_edges = m_scope.RentList<(int Low, int High)>();
            m_from = m_scope.RentList<float>();
            m_to = m_scope.RentList<float>();
            m_uniform = uniform;
            if (uniform.HasValue) { m_round = Rounds; }
        } catch {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets the mesh edges the cut searches for a boundary.</summary>
    public int Edges => m_edges.Length;
    public int QuarterEdges => m_edgeOf.Count - Edges;
    public int QuarterFaces { get; private set; }

    /// <summary>Releases the cut's working storage and its charges; the contour is the caller's.</summary>
    public void Dispose() {
        m_siteAt?.Dispose();
        m_scope.Dispose();
    }

    /// <summary>Writes the points the next round samples into a buffer, in the frame the contour is in; none once every
    /// round is answered.</summary>
    /// <param name="into">The buffer the round replaces: it ends as long as the round, each point a little outside the
    /// surface, and empty once every round is answered.</param>
    /// <returns>The round's point count, the buffer's length.</returns>
    public int Points(OwnedBuffer<Vector4> into) {
        var (next, worked) = (-1, false);

        _ = Weld(budget: WorkBudget.Unbounded, worked: ref worked);
        _ = WritePoints(budget: WorkBudget.Unbounded, into: into, next: ref next, worked: ref worked);

        return into.Length;
    }
    /// <summary>Starts writing the points the next round samples (<see cref="Points"/>) as resumable work.</summary>
    /// <param name="into">The buffer the round replaces, which the writing alone touches until it ends.</param>
    /// <returns>The writing, which the caller advances until it ends and then reads the round's point count from
    /// (<see cref="Writing.Count"/>).</returns>
    public Writing BeginPoints(OwnedBuffer<Vector4> into) => new(cut: this, into: into);
    /// <summary>Answers the round <see cref="Points"/> last returned.</summary>
    /// <param name="materials">One material per point, in the points' order.</param>
    public void Answer(ReadOnlySpan<int> materials) {
        var (next, worked) = (-1, false);

        _ = Weld(budget: WorkBudget.Unbounded, worked: ref worked);
        _ = TakeAnswer(budget: WorkBudget.Unbounded, materials: materials, next: ref next, worked: ref worked);
    }
    /// <summary>Starts answering the round <see cref="Points"/> last returned (<see cref="Answer"/>) as resumable work.</summary>
    /// <param name="materials">One material per point, in the points' order, which stay unchanged until the answer ends.</param>
    /// <returns>The answer, which the caller advances until it ends; the cut has moved to the next round once it has.</returns>
    public Answering BeginAnswer(ReadOnlyMemory<int> materials) => new(cut: this, materials: materials);

    /// <summary>Builds the mesh once every round is answered: each quad by the quarter rule, or cut along its boundary
    /// where its vertices disagree.</summary>
    /// <param name="products">The transient planes' owner, or null for managed planes. A scoped mesh remains readable
    /// only until this owner is disposed; publication copies it before then.</param>
    /// <returns>The mesh, in the frame the contour is in; <see langword="null"/> for a contour with no quad.</returns>
    /// <exception cref="InvalidOperationException">The mesh grows past <see cref="MaxTrianglesPerQuad"/> triangles or
    /// <see cref="MaxVerticesPerQuad"/> added vertices for each contour quad. The contour bounds the lists, so a cut that
    /// does not end fails its group by name instead of taking the process.</exception>
    /// <exception cref="ArgumentException">The mesh is malformed (<see cref="SdfMesh"/>), as one of no triangle is.</exception>
    public SdfMesh? Build(RentedScope? products = null) {
        using var building = BeginBuild(products: products);

        while (!building.Advance(budget: WorkBudget.Unbounded)) { }

        return building.Take();
    }
    /// <summary>Starts building the mesh once every round is answered (<see cref="Build"/>) as resumable work.</summary>
    /// <param name="products">The transient planes' owner, or null for managed planes, as <see cref="Build"/> takes it.</param>
    /// <param name="sampleFans">Whether the caller can submit and answer indexed fan checks between stages.</param>
    /// <returns>The build, which the caller advances until it ends, takes the mesh from (<see cref="Building.Take"/>) and
    /// disposes.</returns>
    public Building BeginBuild(RentedScope? products = null, bool sampleFans = false) =>
        new(cut: this, products: products, sampleFans: sampleFans);

    // Welds the contour's vertices into sites (m_site, m_siteAt) from where the weld stands, in vertex order, until every
    // vertex has its site or the budget is spent at a resume point; returns whether every vertex has its site. Every
    // operation runs it first, so the sites are whole before anything reads them, whichever operation comes first.
    private bool Weld(WorkBudget budget, ref bool worked) {
        var count = m_site.Length;
        var vertex = m_welded;
        var positions = MemoryMarshal.Cast<float, Vector3>(m_contour.Positions.Span);

        while (vertex < count) {
            var end = Math.Min(val1: count, val2: (vertex + ItemsPerCheck));

            for (; (vertex < end); vertex++) {
                m_site[vertex] = m_siteAt.Site(positions, vertex);
            }
            m_welded = vertex;
            worked = true;
            if ((vertex < count) && budget.Spent) { return false; }
        }

        return true;
    }
    // Writes the next round's points into a buffer from where `next` stands (-1 before the round's first step, which sizes
    // the buffer), a stride of items at a time, until the round is whole or the budget is spent at a resume point; returns
    // whether the round is whole. The first round's items are the quads, each its four quarters, then the vertices; a
    // later round's are the searched edges, each its interval's middle, and none once every round is answered.
    private bool WritePoints(OwnedBuffer<Vector4> into, ref int next, WorkBudget budget, ref bool worked) {
        var contour = m_contour;
        var quadCount = contour.QuadCount;
        var first = (m_round < 0);
        var count = (first ? (quadCount + contour.VertexCount) : (((m_round >= Rounds) || (m_edges.Length == 0)) ? 0 : m_edges.Length));
        var item = next;

        if (item < 0) {
            into.Resize(length: (first ? ((4 * quadCount) + contour.VertexCount) : count), clear: false, preserve: false);
            item = 0;
        }
        while (item < count) {
            var end = Math.Min(val1: count, val2: (item + ItemsPerCheck));
            var points = into.GetSpan();

            for (; (item < end); item++) {
                if (!first) {
                    var (position, normal) = Along(edge: item, t: (0.5f * (m_from[item] + m_to[item])));

                    points[item] = Lifted(normal: normal, position: position);
                } else if (item < quadCount) {
                    WriteQuarters(points: points, quad: item);
                } else {
                    var vertex = (item - quadCount);

                    points[((4 * quadCount) + vertex)] = Lifted(normal: Normal(vertex: m_site[vertex]), position: Position(vertex: vertex));
                }
            }
            next = item;
            worked = true;
            if ((item < count) && budget.Spent) { return false; }
        }
        next = item;

        return true;
    }
    // The two rows share the same horizontal interpolants. Keep the bilinear evaluation order
    // and the winding of the four queries, including a triangle's repeated last corner.
    private void WriteQuarters(Span<Vector4> points, int quad) {
        var corners = m_contour.Quads.Span.Slice(length: 4, start: (4 * quad));
        var (a, b, c, d) = (corners[0], corners[1], corners[2], corners[3]);
        var (pa, pb, pc, pd) = (Position(a), Position(b), Position(c), Position(d));
        var (na, nb, nc, nd) = (Normal(a), Normal(b), Normal(c), Normal(d));
        var at = 4 * quad;

        for (var column = 0; column < 2; column++) {
            var u = column == 0 ? 0.25f : 0.75f;
            var p0 = Vector3.Lerp(pa, pb, u);
            var p1 = Vector3.Lerp(pd, pc, u);
            var n0 = Vector3.Lerp(na, nb, u);
            var n1 = Vector3.Lerp(nd, nc, u);
            points[at + column] = Lifted(Vector3.Lerp(p0, p1, 0.25f), Vector3.Lerp(n0, n1, 0.25f));
            points[at + 3 - column] = Lifted(Vector3.Lerp(p0, p1, 0.75f), Vector3.Lerp(n0, n1, 0.75f));
        }
    }
    // Takes a round's answer from where `next` stands (-1 before the round's first step), a stride of items at a time,
    // until the round is answered or the budget is spent at a resume point; returns whether the round is answered, which
    // moves the cut to the next. The first round's first step keeps the quarters' materials; its items are the vertices,
    // each taking its site's material, then the quads, each adding the edges it searches, and the edges' intervals start
    // whole once they are all known. A later round's items are the searched edges, each halving its interval.
    private bool TakeAnswer(ReadOnlySpan<int> materials, ref int next, WorkBudget budget, ref bool worked) {
        var contour = m_contour;
        var (vertexCount, quadCount) = (contour.VertexCount, contour.QuadCount);
        var first = (m_round < 0);
        var count = (first ? (vertexCount + quadCount) : m_edges.Length);
        var item = next;

        Span<int> triangle = stackalloc int[3];

        if (item < 0) {
            if (first) {
                m_quarters.CopyFrom(source: materials[..(4 * quadCount)]);
                m_vertices.Resize(length: vertexCount, clear: false, preserve: false);
                worked = true;
            }
            item = 0;
        }
        while (item < count) {
            var end = Math.Min(val1: count, val2: (item + ItemsPerCheck));

            for (; (item < end); item++) {
                if (!first) {
                    var middle = (0.5f * (m_from[item] + m_to[item]));

                    if (materials[item] == m_vertices[m_edges[item].Low]) {
                        m_from[item] = middle;
                    } else {
                        m_to[item] = middle;
                    }
                } else if (item < vertexCount) {
                    m_vertices[item] = materials[((4 * quadCount) + m_site[item])];
                } else {
                    Search(quad: (item - vertexCount), triangle: triangle);
                }
            }
            next = item;
            worked = true;
            if ((item < count) && budget.Spent) { return false; }
        }
        next = item;
        if (first) {
            m_from.Resize(length: m_edges.Length, clear: true, preserve: false);
            m_to.Resize(length: m_edges.Length, clear: false, preserve: false);
            m_to.GetSpan().Fill(value: 1f);
        }
        m_round++;

        return true;
    }
    // Adds each edge of a quad whose vertices disagree, whose ends disagree too, to the edges searched, once, in the order
    // its halves name them.
    private void Search(int quad, Span<int> triangle) {
        if (!Mixed(quad: quad)) {
            if (Uniform(m_quarters.AsSpan(4 * quad, 4))) { return; }
            QuarterFaces++;
            var corners = m_contour.Quads.Span.Slice(4 * quad, 4);
            for (var side = 0; side < 4; side++) {
                var ends = Key(m_site[corners[side]], m_site[corners[(side + 1) & 3]]);
                var low = Position(ends.Low);
                var high = Position(ends.High);
                // A midpoint rounded onto an endpoint leaves the same edge after splitting. Never queue it.
                var point = Vector3.Lerp(low, high, 0.5f);
                if (point != low && point != high) { _ = m_edgeOf.TryAdd(EdgeKey(ends), QuarterEdge); }
            }
            return;
        }

        for (var half = 0; (half < Halves(quad: quad)); half++) {
            Half(half: half, quad: quad, triangle: triangle);
            for (var side = 0; (side < 3); side++) {
                var (a, b) = (triangle[side], triangle[((side + 1) % 3)]);

                if (m_vertices[a] == m_vertices[b]) { continue; }

                var key = Key(a: m_site[a], b: m_site[b]);

                if (m_edgeOf.TryAdd(key: EdgeKey(key: key), value: m_edges.Length)) { m_edges.Add(item: key); }
            }
        }
    }

    // Where a searched edge's boundary lies, as a fraction of the way from its lower site: an interval still touching an
    // end after every round lies at that end, and so does one within CreaseReach of an end whose site lies on a crease
    // (SdfContour.Features). Two shapes that meet at a crease change material at the crease vertex itself, and a point
    // lifted off the chord across the crease reads either shape a few rounds out from it: a boundary placed there is a
    // sliver along the crease, turned out of both faces.
    private float Boundary(int edge) {
        var (from, to) = (m_from[edge], m_to[edge]);

        if (from <= 0f) { return 0f; }
        if (to >= 1f) { return 1f; }

        var (low, high) = m_edges[edge];

        if ((to <= CreaseReach) && OnCrease(site: low)) { return 0f; }
        if ((from >= (1f - CreaseReach)) && OnCrease(site: high)) { return 1f; }

        return (0.5f * (from + to));
    }
    private bool OnCrease(int site) => ((site < m_contour.Features.Length) && m_contour.Features.Span[site]);
    private static bool Uniform(ReadOnlySpan<int> quarter) =>
        quarter[0] == quarter[1] && quarter[0] == quarter[2] && quarter[0] == quarter[3];
    // Whether a quad's vertices report more than one material.
    private bool Mixed(int quad) {
        var corners = m_contour.Quads.Span.Slice(length: 4, start: (4 * quad));
        var material = m_vertices[corners[0]];

        return ((m_vertices[corners[1]] != material) || (m_vertices[corners[2]] != material) || (m_vertices[corners[3]] != material));
    }
    // The triangles a quad meshes as: two along its first diagonal, or one where its last two vertices are one.
    private int Halves(int quad) => ((m_contour.Quads.Span[((4 * quad) + 2)] == m_contour.Quads.Span[((4 * quad) + 3)]) ? 1 : 2);
    private void Half(int quad, int half, Span<int> triangle) {
        var corners = m_contour.Quads.Span.Slice(length: 4, start: (4 * quad));

        triangle[0] = corners[0];
        triangle[1] = corners[(1 + half)];
        triangle[2] = corners[(2 + half)];
    }
    private static (int Low, int High) Key(int a, int b) => ((a < b) ? (a, b) : (b, a));
    // A sorted site pair as one word: the pair's table key.
    private static long EdgeKey((int Low, int High) key) => PackedIntPair.Pack(high: key.Low, low: key.High);
    // The point a fraction `t` along a searched edge from its lower vertex, and the normal there; an end is the vertex's
    // own position exactly, so a boundary at an end coincides with it and the pieces there have no area.
    private (Vector3 Position, Vector3 Normal) Along(int edge, float t) {
        var (low, high) = m_edges[edge];

        if (t <= 0f) { return (Position(vertex: low), Normal(vertex: low)); }
        if (t >= 1f) { return (Position(vertex: high), Normal(vertex: high)); }

        return (Vector3.Lerp(value1: Position(vertex: low), value2: Position(vertex: high), amount: t), Vector3.Lerp(value1: Normal(vertex: low), value2: Normal(vertex: high), amount: t));
    }
    private Vector3 Position(int vertex) => m_contour.PositionOf(vertex: vertex);
    private Vector3 Normal(int vertex) => m_contour.NormalOf(vertex: vertex);
    private static Vector3 Bilinear(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 at) =>
        Vector3.Lerp(value1: Vector3.Lerp(amount: at.X, value1: a, value2: b), value2: Vector3.Lerp(amount: at.X, value1: d, value2: c), amount: at.Y);
    // A surface point lifted along its normal to where a field hit would read its material.
    private static Vector4 Lifted(Vector3 position, Vector3 normal) {
        var length = normal.Length();

        return new Vector4(value: (position + ((length > 0f) ? (normal * (Lift / length)) : Vector3.Zero)), w: 1f);
    }

    /// <summary>
    /// The writing of a round's points (<see cref="BeginPoints"/>) as resumable work: the weld of the contour's vertices
    /// into sites while it stands unfinished, then the round's points, with a resume point between the two and every stride
    /// of each one's items. It changes nothing of the cut's but the weld's progress, which the next operation resumes, so
    /// one dropped unfinished leaves the cut whole and its buffer holding no round.
    /// </summary>
    public sealed class Writing : IResumableWork {
        private readonly SdfMeshMaterialCut m_cut;
        private readonly OwnedBuffer<Vector4> m_into;
        // The round's next item (SdfMeshMaterialCut.WritePoints), -1 before its first step.
        private int m_next = -1;
        private bool m_ended;

        internal Writing(SdfMeshMaterialCut cut, OwnedBuffer<Vector4> into) {
            m_cut = cut;
            m_into = into;
        }

        /// <summary>Gets the round's point count, the buffer's length, once the writing has ended: zero once every round is
        /// answered.</summary>
        /// <exception cref="InvalidOperationException">The writing has not ended.</exception>
        public int Count => (m_ended ? m_into.Length : throw new InvalidOperationException(message: "the material cut's round has no count before its points are written"));

        /// <inheritdoc/>
        public bool Advance(WorkBudget budget) {
            if (m_ended) { return true; }

            var worked = false;

            // A resume point between the weld and the round, once the call has welded.
            if (!m_cut.Weld(budget: budget, worked: ref worked) || (worked && budget.Spent)) { return false; }

            m_ended = m_cut.WritePoints(budget: budget, into: m_into, next: ref m_next, worked: ref worked);

            return m_ended;
        }
    }

    /// <summary>
    /// The answer of a round (<see cref="BeginAnswer"/>) as resumable work: the weld of the contour's vertices into sites
    /// while it stands unfinished, then the round's materials, with a resume point between the two and every stride of each
    /// one's items. The cut moves to the next round once the answer ends; one dropped unfinished leaves the cut fit only to
    /// be disposed.
    /// </summary>
    public sealed class Answering : IResumableWork {
        private readonly SdfMeshMaterialCut m_cut;
        private readonly ReadOnlyMemory<int> m_materials;
        // The round's next item (SdfMeshMaterialCut.TakeAnswer), -1 before its first step.
        private int m_next = -1;
        private bool m_ended;

        internal Answering(SdfMeshMaterialCut cut, ReadOnlyMemory<int> materials) {
            m_cut = cut;
            m_materials = materials;
        }

        /// <inheritdoc/>
        public bool Advance(WorkBudget budget) {
            if (m_ended) { return true; }

            var worked = false;

            // A resume point between the weld and the round, once the call has welded.
            if (!m_cut.Weld(budget: budget, worked: ref worked) || (worked && budget.Spent)) { return false; }

            m_ended = m_cut.TakeAnswer(budget: budget, materials: m_materials.Span, next: ref m_next, worked: ref worked);

            return m_ended;
        }
    }

    /// <summary>
    /// The build of a cut's mesh (<see cref="BeginBuild"/>) as resumable work, in phases: the weld of the contour's
    /// vertices into sites while it stands unfinished, the contour's vertices, each quad by the quarter rule or cut along
    /// its boundary, the split of every triangle that holds a quartered edge whole, the closure of seams and
    /// opposed fans, then the copy and validation of the final planes. Each phase keeps a cursor over its items
    /// and reads its budget every stride of them, and the build reads it between phases. The lists and tables are native
    /// working storage charged to the cut's owner, released once the mesh is made, the build fails, or it is disposed; the
    /// mesh's planes are the products' (managed without products), which the build never releases, so disposal after
    /// <see cref="Take"/> leaves the mesh whole, and a build dropped in its copy leaves the planes it made to the products.
    /// The build reads the cut's answered rounds and changes nothing of the cut's but the weld's progress, so the cut must
    /// stay undisposed, and run no other operation, until the build ends.
    /// </summary>
    public sealed class Building : IResumableWork, IDisposable {
        // The mesh's planes the copy makes, in the order the mesh names them: indices, normals, positions, triangle
        // materials, sites.
        private const int Planes = 5;

        private readonly SdfMeshMaterialCut m_cut;
        private readonly RentedScope? m_products;
        // The lists and tables are working storage the mesh's planes are copied from, native and released with the build.
        private readonly RentedScope m_scope;
        private readonly OwnedBuffer<Vector3> m_positions;
        private readonly OwnedBuffer<int> m_sites;
        // The site of each vertex the cut adds at a place no contour vertex stands.
        private readonly SdfMeshWeld m_addedSites;
        private readonly OwnedBuffer<Vector3> m_normals;
        private readonly OwnedBuffer<uint> m_indices;
        private readonly OwnedBuffer<uint> m_triangleMaterials;
        // Each searched edge's boundary point, between the last interval's ends, as a vertex for the pieces it bounds, its
        // normal blended between the vertices of the triangle that names it. Where those two normals turn apart past the
        // turn the contour split its creases at (SdfContour.CreaseCosine) the boundary runs along a crease (a raised
        // plate's foot, a bezel's rim), and each piece takes its own end's normal there: a normal blended across the
        // crease shades the piece on the face as a spike of the face beyond it. Every vertex of one edge lies at its one
        // point. An interval still touching an end after every round puts the boundary at that end's vertex: a piece a
        // thirty-second of an edge wide is a sliver whose facing is rounding noise, and the triangle that would hold it has
        // no area and is dropped on both sides of its edges. Keyed by the vertex pair (which fixes the searched edge) and
        // the side a crease gives its own piece: none, the lower vertex's or the higher's, two bits below the pair.
        private readonly OwnedLongMap<uint> m_boundary;
        // A quartered quad's edge middles, one vertex per pair of corner vertices, and the site pairs of the edges they
        // split: the triangle across such an edge takes the middle too (Splits), so the quartering leaves no T-junction,
        // which the audit and the preview would count as an open edge. The position is the midpoint of the sites in site
        // order, so a copy made for a crease's other side lands at the same bits and welds to it; the normal is the pair's
        // own, so the copy shades its own face. Two sites a rounding step apart have no point between them: their middle
        // is one of them, the edge has nothing to split at, and it is not a quartered edge (the split of a triangle across
        // it would hold that edge again, without end).
        private readonly OwnedLongMap<uint> m_middles;
        // The triangles the split pass holds to look at, the last on top.
        private readonly OwnedBuffer<int> m_pending;
        private readonly long m_triangleLimit;
        private readonly long m_vertexLimit;

        private Phase m_phase;
        // The next item of the phase's loop: a vertex, a quad, a triangle the quads meshed, or an element of the plane the
        // copy stands in.
        private int m_next;
        // The triangles the quads meshed, which the split pass walks.
        private int m_meshed;
        // The plane the copy stands in, and the planes it has made.
        private int m_plane;
        private Memory<uint> m_indexPlane;
        private Memory<Vector3> m_normalPlane;
        private Memory<Vector3> m_positionPlane;
        private Memory<uint> m_materialPlane;
        private Memory<int> m_sitePlane;
        private SdfMesh? m_mesh;
        private SdfMesh.Construction? m_check;
        private SdfLatticeSteps? m_seams;
        private StrongBox<bool>? m_moved;
        private readonly bool m_sampleFans;

        // A successful advance with an unfinished probe means the next batch of centres is ready.
        // The group retains this build until the field answers or the group retires.
        internal SdfFanProbes? FanProbes { get; private set; }

        // The phases in order; a build past them has ended, its mesh taken or not, and one failed or disposed unfinished
        // runs no more.
        private enum Phase {
            Sites,
            Vertices,
            Quads,
            Splits,
            Seams,
            Topology,
            Probe,
            Fans,
            Codes,
            Copy,
            Mesh,
            Ended,
            Taken,
            Failed,
        }

        internal Building(SdfMeshMaterialCut cut, RentedScope? products, bool sampleFans) {
            m_sampleFans = sampleFans;
            var contour = cut.m_contour;
            var sites = checked(cut.Edges + cut.QuarterEdges + cut.QuarterFaces);

            m_cut = cut;
            m_products = products;
            m_triangleLimit = (((long)MaxTrianglesPerQuad) * contour.QuadCount);
            m_vertexLimit = (contour.VertexCount + (((long)MaxVerticesPerQuad) * contour.QuadCount));
            m_scope = new RentedScope(allocator: cut.m_scope.Allocator, owner: cut.m_scope.Owner);
            try {
                m_positions = m_scope.RentList<Vector3>(capacity: checked(contour.VertexCount + sites));
                m_sites = m_scope.RentList<int>(capacity: checked(contour.VertexCount + sites));
                m_addedSites = new SdfMeshWeld(capacity: sites, allocator: cut.m_scope.Allocator, owner: cut.m_scope.Owner);
                m_normals = m_scope.RentList<Vector3>(capacity: checked(contour.VertexCount + sites));
                m_indices = m_scope.RentList<uint>(capacity: (6 * contour.QuadCount));
                m_triangleMaterials = m_scope.RentList<uint>(capacity: (2 * contour.QuadCount));
                m_boundary = m_scope.LongMap<uint>();
                m_middles = m_scope.LongMap<uint>();
                m_pending = m_scope.RentList<int>();
            } catch {
                Release();
                throw;
            }
            // A contour with no quad meshes to no mesh.
            if (contour.QuadCount == 0) { End(mesh: null); }
        }

        /// <summary>Runs until a fan window is ready for sampling or the mesh has ended.</summary>
        /// <param name="budget">The worker's current unit.</param>
        /// <returns>True at the next window or the end, false if the worker must resume this stage.</returns>
        /// <exception cref="InvalidOperationException">The mesh grows past its bound (<see cref="Build"/>), or the build
        /// failed or was disposed before it ended.</exception>
        /// <exception cref="ArgumentException">The mesh is malformed (<see cref="SdfMesh"/>), as one of no triangle is.</exception>
        public bool Advance(WorkBudget budget) {
            if (m_phase == Phase.Failed) { throw new InvalidOperationException(message: "the material cut's build failed or was disposed before it ended"); }

            var worked = false;

            try {
                while (m_phase < Phase.Ended) {
                    // A resume point between phases, once the call has done some work.
                    if ((worked && budget.Spent) || !Step(budget: budget, worked: ref worked)) { return false; }
                    if (m_phase == Phase.Probe && FanProbes is { Complete: false, Points.IsEmpty: false }) { return true; }
                }
            } catch {
                Fail();
                throw;
            }

            return true;
        }
        /// <summary>Takes the mesh once <see cref="Advance"/> has answered that the build ended.</summary>
        /// <returns>The mesh, in the frame the contour is in, its planes the products' (managed without products);
        /// <see langword="null"/> for a contour with no quad.</returns>
        /// <exception cref="InvalidOperationException">The build has not ended, or its mesh was taken.</exception>
        public SdfMesh? Take() {
            if (m_phase != Phase.Ended) { throw new InvalidOperationException(message: "the material cut's build holds no mesh to take: it has not ended, or its mesh was taken"); }

            var mesh = m_mesh;

            (m_mesh, m_phase) = (null, Phase.Taken);

            return mesh;
        }
        /// <summary>Releases the build's working storage, ending a build that has not ended; the mesh's planes, taken or
        /// not, and those a build dropped in its copy made, are the products', which it never releases.</summary>
        public void Dispose() {
            if (m_phase < Phase.Ended) { m_phase = Phase.Failed; }
            Release();
        }

        // Runs the phase the build stands in until it ends, moving the build to the next, or until the budget is spent at
        // one of its resume points; returns whether the phase ended.
        private bool Step(WorkBudget budget, ref bool worked) {
            switch (m_phase) {
                case Phase.Sites:
                    if (!m_cut.Weld(budget: budget, worked: ref worked)) { return false; }
                    m_phase = Phase.Vertices;
                    return true;
                case Phase.Vertices:
                    if (!Vertices(budget: budget, worked: ref worked)) { return false; }
                    (m_phase, m_next) = (Phase.Quads, 0);
                    return true;
                case Phase.Quads:
                    if (!Quads(budget: budget, worked: ref worked)) { return false; }
                    // Only a quartered edge leaves a triangle to split.
                    (m_phase, m_next, m_meshed) = (((m_cut.QuarterEdges > 0) ? Phase.Splits : Phase.Seams), 0, (m_indices.Length / 3));
                    return true;
                case Phase.Splits:
                    if (!Splits(budget: budget, worked: ref worked)) { return false; }
                    m_phase = Phase.Seams;
                    return true;
                case Phase.Seams:
                    if (m_cut.SeamField is { Field.IndexesRegions: false } seams && m_positions.Length > m_cut.m_contour.VertexCount) {
                        m_seams ??= m_cut.m_contour.BeginSettleCut(m_positions.Memory, m_indices.Memory, m_sites.Memory,
                            seams.Field, seams.Cell, m_scope.Allocator, m_scope.Owner);
                        if (!m_seams.Advance(budget)) { return false; }
                        m_seams.Dispose();
                        m_seams = null;
                        worked = true;
                    }
                    m_phase = Phase.Topology;
                    return true;
                case Phase.Topology:
                    m_seams ??= SdfMeshShell.Begin(m_positions, m_sites, m_indices, m_triangleMaterials,
                        m_normals, m_triangleLimit, m_vertexLimit, m_scope.Allocator, m_scope.Owner);
                    if (!m_seams.Advance(budget)) { return false; }
                    m_seams.Dispose();
                    m_seams = null;
                    Within();
                    worked = true;
                    // Keep small indexed meshes on the worker to avoid a dispatch for a few faces.
                    if (m_sampleFans && m_cut.SeamField is { Field.IndexesRegions: true, Cell: > 0f } indexed &&
                        m_indices.Length >= 3 * 256) {
                        FanProbes = new SdfFanProbes(m_positions.Memory, m_indices.Memory, m_sites.Memory, indexed.Cell, m_scope);
                        m_phase = Phase.Probe;
                    } else {
                        m_phase = Phase.Fans;
                    }
                    return true;
                case Phase.Probe:
                    if (!FanProbes!.Complete) { return FanProbes.Prepare(budget); }
                    m_phase = Phase.Fans;
                    return true;
                case Phase.Fans:
                    // The closed shell now has all neighbours, including faces created at a split T.
                    // Its incident lists replace the topology scratch and retire before the product copy.
                    if (m_cut.SeamField is { } final) {
                        m_moved ??= new StrongBox<bool>();
                        m_seams ??= m_cut.m_contour.BeginSettleFans(m_positions.Memory, m_indices.Memory,
                            m_sites.Memory, final.Field, final.Cell, m_scope.Allocator, m_scope.Owner, m_moved, FanProbes);
                        if (!m_seams.Advance(budget)) { return false; }
                        m_seams.Dispose();
                        m_seams = null;
                        worked = true;
                    }
                    m_phase = Phase.Codes;
                    return true;
                case Phase.Codes:
                    // Even a move of less than a storage step can give two different sites one code.
                    if (m_moved is { Value: true }) {
                        m_seams ??= SdfMeshShell.BeginRecode(m_positions, m_sites, m_scope.Allocator, m_scope.Owner);
                        if (!m_seams.Advance(budget)) { return false; }
                        m_seams.Dispose();
                        m_seams = null;
                        worked = true;
                    }
                    (m_phase, m_next) = (Phase.Copy, 0);
                    return true;
                case Phase.Copy:
                    if (!Copy(budget: budget, worked: ref worked)) { return false; }
                    m_phase = Phase.Mesh;
                    return true;
                default:
                    m_check ??= new SdfMesh.Construction(indices: m_indexPlane, normals: m_normalPlane, positions: m_positionPlane, triangleMaterials: m_materialPlane);
                    if (!m_check.Advance(budget)) { return false; }
                    End(mesh: new SdfMesh(m_check) { Products = m_products, BakedSites = m_sitePlane });
                    worked = true;
                    return true;
            }
        }
        // Adds the contour's vertices, from the cursor on, as the mesh's first vertices.
        private bool Vertices(WorkBudget budget, ref bool worked) {
            var cut = m_cut;
            var count = cut.m_contour.VertexCount;
            var vertex = m_next;
            var positions = MemoryMarshal.Cast<float, Vector3>(cut.m_contour.Positions.Span);
            var normals = MemoryMarshal.Cast<float, Vector3>(cut.m_contour.Normals.Span);

            while (vertex < count) {
                var size = Math.Min(count - vertex, ItemsPerCheck);
                m_positions.AddRange(positions.Slice(vertex, size));
                m_sites.AddRange(cut.m_site.AsSpan(vertex, size));
                var into = m_normals.Extend(size);
                for (var i = 0; i < size; i++) {
                    var normal = normals[vertex + i];
                    var length = normal.Length();
                    into[i] = length > 0f ? normal / length : normal;
                }
                vertex += size;
                Within();
                m_next = vertex;
                worked = true;
                if ((vertex < count) && budget.Spent) { return false; }
            }

            return true;
        }
        // Meshes the quads, from the cursor on.
        private bool Quads(WorkBudget budget, ref bool worked) {
            var count = m_cut.m_contour.QuadCount;
            var quad = m_next;

            Span<int> triangle = stackalloc int[3];

            while (quad < count) {
                var end = Math.Min(val1: count, val2: (quad + QuadsPerCheck));

                if (m_cut.m_uniform is { } material) {
                    Whole(quad, end, material);
                    quad = end;
                } else {
                    for (; (quad < end); quad++) { MeshQuad(quad: quad, triangle: triangle); }
                }
                m_next = quad;
                worked = true;
                if ((quad < count) && budget.Spent) { return false; }
            }

            return true;
        }
        // A closed one-material field names no boundary. Append its whole triangles in contour order,
        // keeping Triangle's zero-area rejection for both diagonals and the repeated end of a triangle.
        private void Whole(int first, int end, int material) {
            var corners = m_cut.m_contour.Quads.Span;
            var positions = m_positions.GetSpan();
            var capacity = 6 * (end - first);
            var indices = m_indices.Extend(capacity);
            var count = 0;
            for (var at = 4 * first; at < 4 * end; at += 4) {
                var a = corners[at];
                var anchor = positions[a];
                for (var half = 0; half < 2; half++) {
                    var b = corners[at + 1 + half];
                    var c = corners[at + 2 + half];
                    if (Vector3.Cross(positions[b] - anchor, positions[c] - anchor).LengthSquared() <= 0f) { continue; }
                    indices[count++] = (uint)a;
                    indices[count++] = (uint)b;
                    indices[count++] = (uint)c;
                }
            }
            if (count != capacity) { m_indices.Resize(m_indices.Length - capacity + count, clear: false); }
            m_triangleMaterials.Extend(count / 3).Fill((uint)Math.Max(0, material));
            Within();
        }
        // Meshes a quad: cut along its boundary where its vertices disagree, else by the quarter rule.
        private void MeshQuad(int quad, Span<int> triangle) {
            var cut = m_cut;
            var corners = cut.m_contour.Quads.Span.Slice(length: 4, start: (4 * quad));

            if (cut.Mixed(quad: quad)) {
                for (var half = 0; (half < cut.Halves(quad: quad)); half++) {
                    cut.Half(half: half, quad: quad, triangle: triangle);

                    var (v0, v1, v2) = (triangle[0], triangle[1], triangle[2]);
                    var (m0, m1, m2) = (cut.m_vertices[v0], cut.m_vertices[v1], cut.m_vertices[v2]);

                    if ((m0 == m1) && (m1 == m2)) {
                        Triangle(a: ((uint)v0), b: ((uint)v1), c: ((uint)v2), material: m0);
                    } else if ((m0 != m1) && (m1 != m2) && (m2 != m0)) {
                        // Three materials: a quad of each about the point between the three edges' boundary points.
                        var (cut01, cut12, cut20) = (On(a: v0, b: v1), On(a: v1, b: v2), On(a: v2, b: v0));
                        var (aSite, bSite, cSite) = (cut.m_site[v0], cut.m_site[v1], cut.m_site[v2]);
                        var (abSite, bcSite, caSite) = (m_sites[(int)cut01], m_sites[(int)cut12], m_sites[(int)cut20]);

                        // If the two cuts from one corner snap to the other corners, that corner owns the whole
                        // interior. Split only at the cut its opposite side shares with the next triangle.
                        if ((bcSite == bSite) && (caSite == aSite)) {
                            Quad(a: (uint)v2, b: (uint)v0, c: cut01, d: (uint)v1, material: m2);
                            continue;
                        }
                        if ((caSite == cSite) && (abSite == bSite)) {
                            Quad(a: (uint)v0, b: (uint)v1, c: cut12, d: (uint)v2, material: m0);
                            continue;
                        }
                        if ((abSite == aSite) && (bcSite == cSite)) {
                            Quad(a: (uint)v1, b: (uint)v2, c: cut20, d: (uint)v0, material: m1);
                            continue;
                        }
                        var centre = Add(
                            normal: ((m_normals[(int)cut01] + m_normals[(int)cut12]) + m_normals[(int)cut20]),
                            point: (((m_positions[(int)cut01] + m_positions[(int)cut12]) + m_positions[(int)cut20]) / 3f)
                        );

                        Piece(a: ((uint)v0), b: cut01, c: centre, d: On(a: v0, b: v2), material: m0);
                        Piece(a: ((uint)v1), b: cut12, c: centre, d: On(a: v1, b: v0), material: m1);
                        Piece(a: ((uint)v2), b: cut20, c: centre, d: On(a: v2, b: v1), material: m2);
                    } else {
                        // Two materials: the corner on its own is cut off by the line between its edges' boundary points.
                        var (odd, s1, s2) = ((m1 == m2) ? (v0, v1, v2) : ((m0 == m2) ? (v1, v2, v0) : (v2, v0, v1)));
                        Triangle(a: ((uint)odd), b: On(a: odd, b: s1), c: On(a: odd, b: s2), material: cut.m_vertices[odd]);
                        Piece(a: On(a: s1, b: odd), b: ((uint)s1), c: ((uint)s2), d: On(a: s2, b: odd), material: cut.m_vertices[s1]);
                    }
                }

                return;
            }

            var quarter = cut.m_quarters.AsSpan(length: 4, start: (4 * quad));

            if (Uniform(quarter)) {
                Quad(a: ((uint)corners[0]), b: ((uint)corners[1]), c: ((uint)corners[2]), d: ((uint)corners[3]), material: quarter[0]);
                return;
            }

            var (p0, p1, p2, p3) = (cut.Position(vertex: corners[0]), cut.Position(vertex: corners[1]), cut.Position(vertex: corners[2]), cut.Position(vertex: corners[3]));
            var (n0, n1, n2, n3) = (cut.Normal(vertex: corners[0]), cut.Normal(vertex: corners[1]), cut.Normal(vertex: corners[2]), cut.Normal(vertex: corners[3]));
            var at = new Vector2(x: 0.5f, y: 0.5f);

            var ab = Middle(a: (uint)corners[0], b: (uint)corners[1]);
            var bc = Middle(a: (uint)corners[1], b: (uint)corners[2]);
            var cd = Middle(a: (uint)corners[2], b: (uint)corners[3]);
            var da = Middle(a: (uint)corners[3], b: (uint)corners[0]);
            var center = Add(normal: Bilinear(a: n0, at: at, b: n1, c: n2, d: n3), point: Bilinear(a: p0, at: at, b: p1, c: p2, d: p3));

            Quad(a: ((uint)corners[0]), b: ab, c: center, d: da, material: quarter[0]);
            Quad(a: ab, b: ((uint)corners[1]), c: bc, d: center, material: quarter[1]);
            Quad(a: center, b: bc, c: ((uint)corners[2]), d: cd, material: quarter[2]);
            Quad(a: da, b: center, c: cd, d: ((uint)corners[3]), material: quarter[3]);
        }
        // Splits every triangle holding a quartered edge whole at the edge's middle, and its halves go back on the stack,
        // since a triangle can hold two such edges. An end is found by its position, not its index: a boundary point that
        // lands on an end of its edge is a vertex of its own at that site. A quarter's own triangles hold no such edge:
        // each of their edges ends at a middle or the centre. The triangles the quads meshed go on the stack one at a time
        // from the cursor on, each once the halves of the one before are done: the order a stack of them all, the first on
        // top, takes them in.
        private bool Splits(WorkBudget budget, ref bool worked) {
            var (indices, sites, pending) = (m_indices, m_sites, m_pending);
            var steps = 0;

            while (true) {
                if (pending.Length == 0) {
                    if (m_next >= m_meshed) { return true; }
                    pending.Add(item: m_next++);
                }

                var at = pending[(pending.Length - 1)];

                pending.Resize(length: (pending.Length - 1), clear: false);
                for (var side = 0; (side < 3); side++) {
                    var (u, v) = (indices[((3 * at) + side)], indices[((3 * at) + ((side + 1) % 3))]);

                    var key = EdgeKey(Key(sites[(int)u], sites[(int)v]));
                    if (!m_cut.m_edgeOf.TryGetValue(key, out var edge) || edge != QuarterEdge) {
                        continue;
                    }

                    var w = indices[((3 * at) + ((side + 2) % 3))];
                    var middle = Middle(a: u, b: v);

                    indices[(3 * at)] = u;
                    indices[((3 * at) + 1)] = middle;
                    indices[((3 * at) + 2)] = w;
                    indices.Add(item: middle); indices.Add(item: v); indices.Add(item: w);
                    m_triangleMaterials.Add(item: m_triangleMaterials[at]);
                    Within();
                    pending.Add(item: at);
                    pending.Add(item: ((indices.Length / 3) - 1));

                    break;
                }
                worked = true;
                if (((++steps % ItemsPerCheck) == 0) && budget.Spent) { return false; }
            }
        }
        // Copies the lists into the mesh's planes, from the cursor on, a run of elements at a time.
        private bool Copy(WorkBudget budget, ref bool worked) {
            while (m_plane < Planes) {
                var whole = m_plane switch {
                    0 => CopyRun(plane: ref m_indexPlane, source: m_indices),
                    1 => CopyRun(plane: ref m_normalPlane, source: m_normals),
                    2 => CopyRun(plane: ref m_positionPlane, source: m_positions),
                    3 => CopyRun(plane: ref m_materialPlane, source: m_triangleMaterials),
                    _ => CopyRun(plane: ref m_sitePlane, source: m_sites),
                };

                worked = true;
                if (whole) { (m_plane, m_next) = ((m_plane + 1), 0); }
                if ((m_plane < Planes) && budget.Spent) { return false; }
            }

            return true;
        }
        // Copies the next run of a list into its plane, which the plane's first run makes in the products (a managed array
        // without them), its elements unspecified, since the runs write every one; returns whether the plane is whole.
        private bool CopyRun<T>(OwnedBuffer<T> source, ref Memory<T> plane) where T : unmanaged {
            if (m_next == 0) {
                plane = ((source.Length == 0) ? Memory<T>.Empty : ((m_products is null) ? GC.AllocateUninitializedArray<T>(length: source.Length) : m_products.Buffer<T>(length: source.Length, clear: false).Memory));
            }

            var count = Math.Min(val1: CopyElements, val2: (source.Length - m_next));

            source.AsSpan(start: m_next, length: count).CopyTo(destination: plane.Span[m_next..]);
            m_next += count;

            return (m_next == source.Length);
        }
        // Ends the build with its mesh, releasing the working storage its planes were copied from.
        private void End(SdfMesh? mesh) {
            (m_mesh, m_phase) = (mesh, Phase.Ended);
            (m_indexPlane, m_normalPlane, m_positionPlane, m_materialPlane, m_sitePlane) = (default, default, default, default, default);
            Release();
        }
        private void Fail() {
            m_phase = Phase.Failed;
            Release();
        }
        // Releases the working storage; the mesh's planes are the products'.
        private void Release() {
            m_seams?.Dispose();
            m_addedSites?.Dispose();
            m_scope.Dispose();
        }

        // Every growth of the lists passes here: the bound is the one door, so no stage can outgrow it.
        private void Within() {
            if ((m_positions.Length > m_vertexLimit) || ((m_indices.Length / 3L) > m_triangleLimit)) {
                throw new InvalidOperationException(message: $"the material cut of {m_cut.m_contour.QuadCount} quads passed its bound of {m_triangleLimit} triangles and {m_vertexLimit} vertices (holding {(m_indices.Length / 3)} and {m_positions.Length})");
            }
        }
        // A vertex, with its site: a contour vertex's own; for a vertex the cut adds, the site of the contour vertex at its
        // place, else of the first vertex the cut added there.
        private uint Add(Vector3 point, Vector3 normal) {
            var length = normal.Length();
            var vertex = m_positions.Length;
            m_positions.Add(item: point);
            // Vertices() copied the original positions first. Both sets stay fixed until seam correction,
            // after every added vertex has its site. Reacquire the span after any growth.
            var positions = m_positions.GetSpan();
            m_sites.Add(m_cut.m_siteAt.TryFind(positions, point, out var original) ? original : m_addedSites.Site(positions, vertex));
            m_normals.Add(item: ((length > 0f) ? (normal / length) : normal));
            Within();

            return ((uint)(m_positions.Length - 1));
        }
        // A triangle, dropping one with no area, as a contour's triangle (its last two vertices one) has.
        private void Triangle(uint a, uint b, uint c, int material) {
            if (Area(a: a, b: b, c: c) <= 0f) { return; }
            m_indices.Add(item: a); m_indices.Add(item: b); m_indices.Add(item: c);
            m_triangleMaterials.Add(item: ((uint)Math.Max(val1: 0, val2: material)));
            Within();
        }
        private void Quad(uint a, uint b, uint c, uint d, int material) {
            Triangle(a: a, b: b, c: c, material: material);
            Triangle(a: a, b: c, c: d, material: material);
        }
        private float Area(uint a, uint b, uint c) => Vector3.Cross(vector1: (m_positions[((int)b)] - m_positions[((int)a)]), vector2: (m_positions[((int)c)] - m_positions[((int)a)])).LengthSquared();
        // A piece's quad, split along the diagonal whose thinner triangle is the fuller: a boundary point at a corner's own
        // vertex puts the next boundary point on the other diagonal, where the first split's second triangle would be a
        // line held twice over the same segment.
        private void Piece(uint a, uint b, uint c, uint d, int material) {
            if (MathF.Min(x: Area(a: a, b: b, c: c), y: Area(a: a, b: c, c: d)) >= MathF.Min(x: Area(a: a, b: b, c: d), y: Area(a: b, b: c, c: d))) {
                Quad(a: a, b: b, c: c, d: d, material: material);
            } else {
                Triangle(a: a, b: b, c: d, material: material);
                Triangle(a: b, b: c, c: d, material: material);
            }
        }
        // The boundary vertex of the edge between `a` and `b` for the piece on `a`'s side (m_boundary).
        private uint On(int a, int b) {
            var cut = m_cut;
            var edge = (cut.m_edgeOf.TryGetValue(key: EdgeKey(key: Key(a: cut.m_site[a], b: cut.m_site[b])), value: out var found) ? found : throw new KeyNotFoundException());
            var middle = cut.Boundary(edge: edge);

            var (aNormal, bNormal) = (Vector3.Normalize(value: cut.Normal(vertex: a)), Vector3.Normalize(value: cut.Normal(vertex: b)));
            var creased = (Vector3.Dot(vector1: aNormal, vector2: bNormal) < SdfContour.CreaseCosine);
            var (low, high) = Key(a: a, b: b);
            var key = ((((long)low) << 33) | (((long)high) << 2) | (creased ? ((a == low) ? 1L : 2L) : 0L));

            if (!m_boundary.TryGetValue(key: key, value: out var vertex)) {
                var fromA = ((cut.m_site[a] == cut.m_edges[edge].Low) ? middle : (1f - middle));

                vertex = Add(normal: (creased ? aNormal : Vector3.Lerp(value1: cut.Normal(vertex: a), value2: cut.Normal(vertex: b), amount: fromA)), point: cut.Along(edge: edge, t: middle).Position);
                m_boundary.Add(key: key, value: vertex);
            }

            return vertex;
        }
        // The middle vertex of the edge between two vertices of a quartered quad (m_middles).
        private uint Middle(uint a, uint b) {
            var key = ((a < b) ? ((((long)a) << 32) | b) : ((((long)b) << 32) | a));

            if (!m_middles.TryGetValue(key: key, value: out var vertex)) {
                var endpoints = Key(a: m_sites[(int)a], b: m_sites[(int)b]);
                var (low, high) = (m_cut.Position(vertex: endpoints.Low), m_cut.Position(vertex: endpoints.High));
                var point = Vector3.Lerp(value1: low, value2: high, amount: 0.5f);

                vertex = Add(normal: (m_normals[(int)a] + m_normals[(int)b]), point: point);
                m_middles.Add(key: key, value: vertex);
            }

            return vertex;
        }
    }
}
