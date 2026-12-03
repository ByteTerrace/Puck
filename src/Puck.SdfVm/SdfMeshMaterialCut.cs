using System.Numerics;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.SignedDistance.Baking;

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

    // The bilinear coordinates of a quad's quarter centres, in the order the quarter rule reads their materials: a quad's
    // corners (a, b, c, d) sit at (0, 0), (1, 0), (1, 1) and (0, 1).
    private static readonly Vector2[] Quarters = [new(x: 0.25f, y: 0.25f), new(x: 0.75f, y: 0.25f), new(x: 0.75f, y: 0.75f), new(x: 0.25f, y: 0.75f)];

    private readonly SdfContour m_contour;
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
    private readonly OwnedLongMap<int> m_edgeOf;
    private readonly OwnedBuffer<(int Low, int High)> m_edges;

    private readonly OwnedBuffer<float> m_from;
    private readonly OwnedBuffer<float> m_to;
    private int m_round = -1;

    /// <summary>Initializes a new instance of the <see cref="SdfMeshMaterialCut"/> class.</summary>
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
            for (var vertex = 0; (vertex < m_site.Length); vertex++) {
                m_site[vertex] = m_siteAt.Site(Position(vertex), vertex);
            }
            m_quarters = m_scope.RentList<int>();
            m_vertices = m_scope.RentList<int>();
            m_edgeOf = m_scope.LongMap<int>();
            m_edges = m_scope.RentList<(int Low, int High)>();
            m_from = m_scope.RentList<float>();
            m_to = m_scope.RentList<float>();
            if (uniform is { } material) {
                m_quarters.Resize(length: (4 * contour.QuadCount), clear: false, preserve: false);
                m_vertices.Resize(length: contour.VertexCount, clear: false, preserve: false);
                m_quarters.GetSpan().Fill(value: material);
                m_vertices.GetSpan().Fill(value: material);
                m_round = Rounds;
            }
        } catch {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets the mesh edges the cut searches for a boundary.</summary>
    public int Edges => m_edges.Length;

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
        if (m_round < 0) {
            var contour = m_contour;

            into.Resize(length: ((4 * contour.QuadCount) + contour.VertexCount), clear: false, preserve: false);

            var points = into.GetSpan();

            for (var quad = 0; (quad < contour.QuadCount); quad++) {
                var corners = contour.Quads.Span.Slice(length: 4, start: (4 * quad));

                for (var quarter = 0; (quarter < 4); quarter++) {
                    var at = Quarters[quarter];
                    var position = Bilinear(a: Position(vertex: corners[0]), b: Position(vertex: corners[1]), c: Position(vertex: corners[2]), d: Position(vertex: corners[3]), at: at);
                    var normal = Bilinear(a: Normal(vertex: corners[0]), b: Normal(vertex: corners[1]), c: Normal(vertex: corners[2]), d: Normal(vertex: corners[3]), at: at);

                    points[((4 * quad) + quarter)] = Lifted(normal: normal, position: position);
                }
            }
            for (var vertex = 0; (vertex < contour.VertexCount); vertex++) {
                points[((4 * contour.QuadCount) + vertex)] = Lifted(normal: Normal(vertex: m_site[vertex]), position: Position(vertex: vertex));
            }

            return points.Length;
        }
        if ((m_round >= Rounds) || (m_edges.Length == 0)) {
            into.Resize(length: 0, clear: false, preserve: false);

            return 0;
        }

        into.Resize(length: m_edges.Length, clear: false, preserve: false);

        var middles = into.GetSpan();

        for (var edge = 0; (edge < m_edges.Length); edge++) {
            var (position, normal) = Along(edge: edge, t: (0.5f * (m_from[edge] + m_to[edge])));

            middles[edge] = Lifted(normal: normal, position: position);
        }

        return middles.Length;
    }
    /// <summary>Answers the round <see cref="Points"/> last returned.</summary>
    /// <param name="materials">One material per point, in the points' order.</param>
    public void Answer(ReadOnlySpan<int> materials) {
        if (m_round < 0) {
            AnswerFirst(materials: materials);
        } else {
            for (var edge = 0; (edge < m_edges.Length); edge++) {
                var middle = (0.5f * (m_from[edge] + m_to[edge]));

                if (materials[edge] == m_vertices[m_edges[edge].Low]) {
                    m_from[edge] = middle;
                } else {
                    m_to[edge] = middle;
                }
            }
        }
        m_round++;
    }

    // The first round's answer: each quarter's and vertex's material, and the edges whose ends disagree.
    private void AnswerFirst(ReadOnlySpan<int> materials) {
        var contour = m_contour;
        var quadCount = contour.QuadCount;

        m_quarters.CopyFrom(source: materials[..(4 * quadCount)]);
        m_vertices.Resize(length: contour.VertexCount, clear: false, preserve: false);
        for (var vertex = 0; (vertex < m_vertices.Length); vertex++) {
            m_vertices[vertex] = materials[((4 * quadCount) + m_site[vertex])];
        }

        Span<int> triangle = stackalloc int[3];

        for (var quad = 0; (quad < quadCount); quad++) {
            if (!Mixed(quad: quad)) {
                continue;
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

        m_from.Resize(length: m_edges.Length, clear: true, preserve: false);
        m_to.Resize(length: m_edges.Length, clear: false, preserve: false);
        m_to.GetSpan().Fill(value: 1f);
    }

    /// <summary>Builds the mesh once every round is answered: each quad by the quarter rule, or cut along its boundary
    /// where its vertices disagree.</summary>
    /// <param name="products">The transient planes' owner, or null for managed planes. A scoped mesh remains readable
    /// only until this owner is disposed; publication copies it before then.</param>
    /// <returns>The mesh, in the frame the contour is in; <see langword="null"/> for a contour with no quad.</returns>
    /// <exception cref="InvalidOperationException">The mesh grows past <see cref="MaxTrianglesPerQuad"/> triangles or
    /// <see cref="MaxVerticesPerQuad"/> added vertices for each contour quad. The contour bounds the lists, so a cut that
    /// does not end fails its group by name instead of taking the process.</exception>
    public SdfMesh? Build(RentedScope? products = null) {
        var contour = m_contour;

        if (contour.QuadCount == 0) { return null; }

        // The lists and tables are working storage the output arrays are copied from, native and released with the build.
        using var scope = new RentedScope(allocator: m_scope.Allocator, owner: m_scope.Owner);
        var positions = scope.RentList<Vector3>(capacity: (contour.VertexCount + m_edges.Length));
        var sites = scope.RentList<int>(capacity: (contour.VertexCount + m_edges.Length));
        using var addedSites = new SdfMeshWeld(capacity: m_edges.Length, allocator: m_scope.Allocator, owner: m_scope.Owner);
        var normals = scope.RentList<Vector3>(capacity: (contour.VertexCount + m_edges.Length));
        var indices = scope.RentList<uint>(capacity: (6 * contour.QuadCount));
        var triangleMaterials = scope.RentList<uint>(capacity: (2 * contour.QuadCount));
        var triangleLimit = (((long)MaxTrianglesPerQuad) * contour.QuadCount);
        var vertexLimit = (contour.VertexCount + (((long)MaxVerticesPerQuad) * contour.QuadCount));

        // Every growth of the lists passes here: the bound is the one door, so no stage can outgrow it.
        void Within() {
            if ((positions.Length > vertexLimit) || ((indices.Length / 3L) > triangleLimit)) {
                throw new InvalidOperationException(message: $"the material cut of {contour.QuadCount} quads passed its bound of {triangleLimit} triangles and {vertexLimit} vertices (holding {(indices.Length / 3)} and {positions.Length})");
            }
        }
        uint Add(Vector3 point, Vector3 normal) {
            var length = normal.Length();

            var vertex = positions.Length;
            sites.Add(vertex < m_site.Length ? m_site[vertex] :
                m_siteAt.TryFind(point, out var original) ? original : addedSites.Site(point, vertex));
            positions.Add(item: point);
            normals.Add(item: ((length > 0f) ? (normal / length) : normal));
            Within();

            return ((uint)(positions.Length - 1));
        }
        // A triangle, dropping one with no area, as a contour's triangle (its last two vertices one) has.
        void Triangle(uint a, uint b, uint c, int material) {
            if (Vector3.Cross(vector1: (positions[((int)b)] - positions[((int)a)]), vector2: (positions[((int)c)] - positions[((int)a)])).LengthSquared() <= 0f) { return; }
            indices.Add(item: a); indices.Add(item: b); indices.Add(item: c);
            triangleMaterials.Add(item: ((uint)Math.Max(val1: 0, val2: material)));
            Within();
        }
        void Quad(uint a, uint b, uint c, uint d, int material) {
            Triangle(a: a, b: b, c: c, material: material);
            Triangle(a: a, b: c, c: d, material: material);
        }
        float Area(uint a, uint b, uint c) => Vector3.Cross(vector1: (positions[((int)b)] - positions[((int)a)]), vector2: (positions[((int)c)] - positions[((int)a)])).LengthSquared();
        // A piece's quad, split along the diagonal whose thinner triangle is the fuller: a boundary point at a corner's own
        // vertex puts the next boundary point on the other diagonal, where the first split's second triangle would be a
        // line held twice over the same segment.
        void Piece(uint a, uint b, uint c, uint d, int material) {
            if (MathF.Min(x: Area(a: a, b: b, c: c), y: Area(a: a, b: c, c: d)) >= MathF.Min(x: Area(a: a, b: b, c: d), y: Area(a: b, b: c, c: d))) {
                Quad(a: a, b: b, c: c, d: d, material: material);
            } else {
                Triangle(a: a, b: b, c: d, material: material);
                Triangle(a: b, b: c, c: d, material: material);
            }
        }

        for (var vertex = 0; (vertex < contour.VertexCount); vertex++) {
            _ = Add(normal: Normal(vertex: vertex), point: Position(vertex: vertex));
        }

        // Each searched edge's boundary point, between the last interval's ends, as a vertex for the pieces it bounds, its
        // normal blended between the vertices of the triangle that names it. Where those two normals turn apart past the
        // turn the contour split its creases at (SdfContour.CreaseCosine) the boundary runs along a crease (a raised
        // plate's foot, a bezel's rim), and each piece takes its own end's normal there: a normal blended across the
        // crease shades the piece on the face as a spike of the face beyond it. Every vertex of one edge lies at its one point. An interval still touching an end after every round puts the
        // boundary at that end's vertex: a piece a thirty-second of an edge wide is a sliver whose facing is rounding noise,
        // and the triangle that would hold it has no area and is dropped on both sides of its edges.
        // Keyed by the vertex pair (which fixes the searched edge) and the side a crease gives its own piece: none, the
        // lower vertex's or the higher's, two bits below the pair.
        var boundary = scope.LongMap<uint>();

        // The boundary vertex of the edge between `a` and `b` for the piece on `a`'s side.
        uint On(int a, int b) {
            var edge = (m_edgeOf.TryGetValue(key: EdgeKey(key: Key(a: m_site[a], b: m_site[b])), value: out var found) ? found : throw new KeyNotFoundException());
            var middle = Boundary(edge: edge);

            var (aNormal, bNormal) = (Vector3.Normalize(value: Normal(vertex: a)), Vector3.Normalize(value: Normal(vertex: b)));
            var creased = (Vector3.Dot(vector1: aNormal, vector2: bNormal) < SdfContour.CreaseCosine);
            var (low, high) = Key(a: a, b: b);
            var key = ((((long)low) << 33) | (((long)high) << 2) | (creased ? ((a == low) ? 1L : 2L) : 0L));

            if (!boundary.TryGetValue(key: key, value: out var vertex)) {
                var fromA = ((m_site[a] == m_edges[edge].Low) ? middle : (1f - middle));

                vertex = Add(normal: (creased ? aNormal : Vector3.Lerp(value1: Normal(vertex: a), value2: Normal(vertex: b), amount: fromA)), point: Along(edge: edge, t: middle).Position);
                boundary.Add(key: key, value: vertex);
            }

            return vertex;
        }

        // A quartered quad's edge middles, one vertex per pair of corner vertices, and the site pairs of the edges they
        // split: the triangle across such an edge takes the middle too (the pass after the quads), so the quartering
        // leaves no T-junction, which the audit and the preview would count as an open edge. The position is the midpoint
        // of the sites in site order, so a copy made for a crease's other side lands at the same bits and welds to it; the
        // normal is the pair's own, so the copy shades its own face. Two sites a rounding step apart have no point
        // between them: their middle is one of them, the edge has nothing to split at, and it is not a quartered edge
        // (the split of a triangle across it would hold that edge again, without end).
        var middles = scope.LongMap<uint>();
        var quartered = scope.LongMap<byte>();

        uint Middle(uint a, uint b) {
            var key = ((a < b) ? ((((long)a) << 32) | b) : ((((long)b) << 32) | a));

            if (!middles.TryGetValue(key: key, value: out var vertex)) {
                var endpoints = Key(sites[(int)a], sites[(int)b]);
                var (low, high) = (Position(vertex: endpoints.Low), Position(vertex: endpoints.High));
                var point = Vector3.Lerp(value1: low, value2: high, amount: 0.5f);

                vertex = Add(normal: (normals[(int)a] + normals[(int)b]), point: point);
                middles.Add(key: key, value: vertex);
                if ((point != low) && (point != high)) { _ = quartered.TryAdd(key: EdgeKey(key: endpoints), value: 0); }
            }

            return vertex;
        }

        Span<int> triangle = stackalloc int[3];

        for (var quad = 0; (quad < contour.QuadCount); quad++) {
            var corners = contour.Quads.Span.Slice(length: 4, start: (4 * quad));

            if (Mixed(quad: quad)) {
                for (var half = 0; (half < Halves(quad: quad)); half++) {
                    Half(half: half, quad: quad, triangle: triangle);

                    var (v0, v1, v2) = (triangle[0], triangle[1], triangle[2]);
                    var (m0, m1, m2) = (m_vertices[v0], m_vertices[v1], m_vertices[v2]);

                    if ((m0 == m1) && (m1 == m2)) {
                        Triangle(a: ((uint)v0), b: ((uint)v1), c: ((uint)v2), material: m0);
                    } else if ((m0 != m1) && (m1 != m2) && (m2 != m0)) {
                        // Three materials: a quad of each about the point between the three edges' boundary points.
                        var (cut01, cut12, cut20) = (On(a: v0, b: v1), On(a: v1, b: v2), On(a: v2, b: v0));
                        var (aSite, bSite, cSite) = (m_site[v0], m_site[v1], m_site[v2]);
                        var (abSite, bcSite, caSite) = (sites[(int)cut01], sites[(int)cut12], sites[(int)cut20]);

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
                            normal: ((normals[(int)cut01] + normals[(int)cut12]) + normals[(int)cut20]),
                            point: (((positions[(int)cut01] + positions[(int)cut12]) + positions[(int)cut20]) / 3f)
                        );

                        Piece(a: ((uint)v0), b: cut01, c: centre, d: On(a: v0, b: v2), material: m0);
                        Piece(a: ((uint)v1), b: cut12, c: centre, d: On(a: v1, b: v0), material: m1);
                        Piece(a: ((uint)v2), b: cut20, c: centre, d: On(a: v2, b: v1), material: m2);
                    } else {
                        // Two materials: the corner on its own is cut off by the line between its edges' boundary points.
                        var (odd, s1, s2) = ((m1 == m2) ? (v0, v1, v2) : ((m0 == m2) ? (v1, v2, v0) : (v2, v0, v1)));
                        Triangle(a: ((uint)odd), b: On(a: odd, b: s1), c: On(a: odd, b: s2), material: m_vertices[odd]);
                        Piece(a: On(a: s1, b: odd), b: ((uint)s1), c: ((uint)s2), d: On(a: s2, b: odd), material: m_vertices[s1]);
                    }
                }

                continue;
            }

            var quarter = m_quarters.AsSpan(length: 4, start: (4 * quad));

            if ((quarter[0] == quarter[1]) && (quarter[0] == quarter[2]) && (quarter[0] == quarter[3])) {
                Quad(a: ((uint)corners[0]), b: ((uint)corners[1]), c: ((uint)corners[2]), d: ((uint)corners[3]), material: quarter[0]);
                continue;
            }

            var (p0, p1, p2, p3) = (Position(vertex: corners[0]), Position(vertex: corners[1]), Position(vertex: corners[2]), Position(vertex: corners[3]));
            var (n0, n1, n2, n3) = (Normal(vertex: corners[0]), Normal(vertex: corners[1]), Normal(vertex: corners[2]), Normal(vertex: corners[3]));

            uint At(Vector2 at) => Add(normal: Bilinear(a: n0, at: at, b: n1, c: n2, d: n3), point: Bilinear(a: p0, at: at, b: p1, c: p2, d: p3));

            var ab = Middle(a: (uint)corners[0], b: (uint)corners[1]);
            var bc = Middle(a: (uint)corners[1], b: (uint)corners[2]);
            var cd = Middle(a: (uint)corners[2], b: (uint)corners[3]);
            var da = Middle(a: (uint)corners[3], b: (uint)corners[0]);
            var center = At(at: new Vector2(x: 0.5f, y: 0.5f));

            Quad(a: ((uint)corners[0]), b: ab, c: center, d: da, material: quarter[0]);
            Quad(a: ab, b: ((uint)corners[1]), c: bc, d: center, material: quarter[1]);
            Quad(a: center, b: bc, c: ((uint)corners[2]), d: cd, material: quarter[2]);
            Quad(a: da, b: center, c: cd, d: ((uint)corners[3]), material: quarter[3]);
        }

        // Every triangle holding a quartered edge whole splits at the edge's middle, and its halves go back on the stack,
        // since a triangle can hold two such edges. An end is found by its position, not its index: a boundary point that
        // lands on an end of its edge is a vertex of its own at that site. A quarter's own triangles hold no such edge:
        // each of their edges ends at a middle or the centre.
        if (quartered.Count > 0) {
            var pending = scope.RentList<int>(capacity: (indices.Length / 3));

            for (var at = ((indices.Length / 3) - 1); (at >= 0); at--) { pending.Add(item: at); }
            while (pending.Length > 0) {
                var at = pending[(pending.Length - 1)];

                pending.Resize(length: (pending.Length - 1), clear: false);
                for (var side = 0; (side < 3); side++) {
                    var (u, v) = (indices[((3 * at) + side)], indices[((3 * at) + ((side + 1) % 3))]);

                    if (!quartered.TryGetValue(key: EdgeKey(key: Key(sites[(int)u], sites[(int)v])), value: out _)) {
                        continue;
                    }

                    var w = indices[((3 * at) + ((side + 2) % 3))];
                    var middle = Middle(a: u, b: v);

                    indices[(3 * at)] = u;
                    indices[((3 * at) + 1)] = middle;
                    indices[((3 * at) + 2)] = w;
                    indices.Add(item: middle); indices.Add(item: v); indices.Add(item: w);
                    triangleMaterials.Add(item: triangleMaterials[at]);
                    Within();
                    pending.Add(item: at);
                    pending.Add(item: ((indices.Length / 3) - 1));

                    break;
                }
            }
        }

        return new SdfMesh(indices: RentedScope.Copy<uint>(products, indices.GetSpan()), normals: RentedScope.Copy<Vector3>(products, normals.GetSpan()), positions: RentedScope.Copy<Vector3>(products, positions.GetSpan()), triangleMaterials: RentedScope.Copy<uint>(products, triangleMaterials.GetSpan())) { Products = products, BakedSites = RentedScope.Copy<int>(products, sites.GetSpan()) };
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
}
