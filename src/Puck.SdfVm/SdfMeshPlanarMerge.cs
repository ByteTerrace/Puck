using System.Numerics;
using System.Runtime.InteropServices;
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
        ArgumentNullException.ThrowIfNull(argument: mesh);
        if (!mesh.HasNormals || (mesh.TriangleCount < 2)) { return mesh; }

        using var scope = new RentedScope(allocator: allocator, owner: owner);
        // The merger reads the mesh's planes throughout its run and builds a new mesh of them.
        using var held = mesh.Hold();

        return new Merger(held: in held, scope: scope, creaseTolerance: creaseTolerance).Run();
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
        ArgumentNullException.ThrowIfNull(argument: mesh);

        var triangles = mesh.TriangleCount;

        if (!mesh.HasNormals || (triangles < 2) || !(distance > 0f)) { return mesh; }

        using var flattening = mesh.Hold();
        var positions = flattening.Positions;
        var normals = flattening.Normals;
        var indices = flattening.Indices;
        var materials = flattening.TriangleMaterials;
        var members = mesh.VertexMembers;
        var cosine = MathF.Cos(x: float.DegreesToRadians(degrees: degrees));
        // The flattening's tables are native scratch, so a bake's flattening of every level gives the collector nothing.
        using var scope = new RentedScope();
        var faces = scope.Buffer<Vector3>(length: triangles);
        // The triangle across each half-edge (corner k of a triangle names its edge from corner k to the next), or -1
        // where a number of triangles other than two share that edge: the half-edges sorted by their edge's key pair up
        // the edges two triangles share.
        var across = scope.Buffer<int>(length: (3 * triangles));

        PairEdges(across: across.GetSpan(), indices: indices.Span, scope: scope);
        for (var triangle = 0; (triangle < triangles); triangle++) {
            faces[triangle] = SdfMeshAudit.FaceNormal(a: positions.Span[((int)indices.Span[(3 * triangle)])], b: positions.Span[((int)indices.Span[((3 * triangle) + 1)])], c: positions.Span[((int)indices.Span[((3 * triangle) + 2)])]);
        }

        // A vertex belongs to one region at most, and a position to two at most: a crease's two copies each join the region
        // on their side, and every copy at the position moves to the line where the two planes meet, so no edge the
        // vertices at one position share opens and the crease between two flattened faces runs straight.
        var site = mesh.Sites();

        var regionOf = scope.Buffer<int>(length: triangles);
        var vertexRegion = scope.Buffer<int>(length: positions.Length);
        var siteRegion = scope.Buffer<int>(length: positions.Length);
        var siteOther = scope.Buffer<int>(length: positions.Length);
        var planes = new List<(Vector3 Normal, double Offset)>();
        var claimedSites = scope.RentList<int>();
        var claimedVertices = scope.RentList<int>();
        // The region's breadth-first frontier: a triangle joins a region once, so it is queued once.
        var queue = scope.Buffer<int>(length: triangles);

        regionOf.GetSpan().Fill(value: -1);
        vertexRegion.GetSpan().Fill(value: -1);
        siteRegion.GetSpan().Fill(value: -1);
        siteOther.GetSpan().Fill(value: -1);

        // A triangle joins a region when its face and each vertex face along the plane, each vertex lies near it, no vertex
        // belongs to another region, and each vertex's position belongs to no other region, or to one other whose plane
        // meets this one on a line within twice the distance of the position.
        bool Fits(int triangle, int region, Vector3 normal, double offset, uint material, byte member) {
            if ((regionOf[triangle] >= 0) || (Vector3.Dot(vector1: faces[triangle], vector2: normal) < cosine) || (((materials.Length == 0) ? 0u : materials.Span[triangle]) != material)) { return false; }
            for (var corner = 0; (corner < 3); corner++) {
                var vertex = ((int)indices.Span[((3 * triangle) + corner)]);
                var point = positions.Span[vertex];
                var place = site.Span[vertex];

                if (((vertexRegion[vertex] >= 0) && (vertexRegion[vertex] != region)) ||
                    ((members.Length != 0) && (members.Span[vertex] != member)) ||
                    (Vector3.Dot(vector1: normals.Span[vertex], vector2: normal) < cosine) ||
                    !(Math.Abs(value: (VectorFunctions.DotWide(first: normal, second: point) - offset)) <= distance)) { return false; }
                if ((siteRegion[place] < 0) || (siteRegion[place] == region) || (siteOther[place] == region)) { continue; }
                // A third region at a position, or one vertex on both sides of a crease, keeps the position as it is.
                if ((siteOther[place] >= 0) || (vertexRegion[vertex] == region)) { return false; }
                if (Crease(first: (normal, offset), second: planes[siteRegion[place]], point: point, parallel: cosine, reach: (2f * distance)) is null) { return false; }
            }

            return true;
        }
        // A grown region's plane: the least-squares plane of its triangles by area (their summed area vectors, through
        // their area-weighted centroid), where every vertex lies within the distance of it; else the seed's, which the
        // region grew against. The seed is one contour triangle whose facing carries the field's noise, which tilts a long
        // face's plane enough to turn its slivers at a corner past the neighbouring face.
        (Vector3 Normal, double Offset) Fitted(Vector3 normal, double offset, ReadOnlySpan<int> taken) {
            var (sum, moment, area) = (Vector3.Zero, 0.0, 0.0);

            foreach (var triangle in taken) {
                var (a, b, c) = (positions.Span[((int)indices.Span[(3 * triangle)])], positions.Span[((int)indices.Span[((3 * triangle) + 1)])], positions.Span[((int)indices.Span[((3 * triangle) + 2)])]);
                var cross = Vector3.Cross(vector1: (b - a), vector2: (c - a));

                sum += cross;
                area += cross.Length();
            }
            if (!(sum.LengthSquared() > 0f)) { return (normal, offset); }

            var fitted = Vector3.Normalize(value: sum);

            foreach (var triangle in taken) {
                var (a, b, c) = (positions.Span[((int)indices.Span[(3 * triangle)])], positions.Span[((int)indices.Span[((3 * triangle) + 1)])], positions.Span[((int)indices.Span[((3 * triangle) + 2)])]);

                moment += (Vector3.Cross(vector1: (b - a), vector2: (c - a)).Length() * ((VectorFunctions.DotWide(first: fitted, second: a) + VectorFunctions.DotWide(first: fitted, second: b) + VectorFunctions.DotWide(first: fitted, second: c)) / 3.0));
            }

            var through = (moment / area);

            foreach (var triangle in taken) {
                for (var corner = 0; (corner < 3); corner++) {
                    if (!(Math.Abs(value: (VectorFunctions.DotWide(first: fitted, second: positions.Span[((int)indices.Span[((3 * triangle) + corner)])]) - through)) <= distance)) { return (normal, offset); }
                }
            }

            return (fitted, through);
        }

        for (var seed = 0; (seed < triangles); seed++) {
            if ((regionOf[seed] >= 0) || (faces[seed] == Vector3.Zero)) { continue; }

            var region = planes.Count;
            var normal = faces[seed];

            var (sa, sb, sc) = (positions.Span[((int)indices.Span[(3 * seed)])], positions.Span[((int)indices.Span[((3 * seed) + 1)])], positions.Span[((int)indices.Span[((3 * seed) + 2)])]);
            var offset = (((VectorFunctions.DotWide(first: normal, second: sa) + VectorFunctions.DotWide(first: normal, second: sb)) + VectorFunctions.DotWide(first: normal, second: sc)) / 3.0);
            var material = ((materials.Length == 0) ? 0u : materials.Span[seed]);
            var member = ((members.Length == 0) ? SdfMesh.NoMember : members.Span[((int)indices.Span[(3 * seed)])]);

            if (!Fits(material: material, member: member, normal: normal, offset: offset, region: region, triangle: seed)) { continue; }

            var (taken, read) = (0, 0);
            var (siteMark, vertexMark) = (claimedSites.Length, claimedVertices.Length);

            void Take(int triangle) {
                regionOf[triangle] = region;
                queue[taken++] = triangle;
                for (var corner = 0; (corner < 3); corner++) {
                    var vertex = ((int)indices.Span[((3 * triangle) + corner)]);
                    var place = site.Span[vertex];

                    if (vertexRegion[vertex] < 0) {
                        vertexRegion[vertex] = region;
                        claimedVertices.Add(item: vertex);
                    }
                    if (siteRegion[place] < 0) {
                        siteRegion[place] = region;
                        claimedSites.Add(item: place);
                    } else if ((siteRegion[place] != region) && (siteOther[place] < 0)) {
                        siteOther[place] = region;
                        claimedSites.Add(item: place);
                    }
                }
            }

            Take(triangle: seed);
            while (read < taken) {
                var triangle = queue[read++];

                for (var corner = 0; (corner < 3); corner++) {
                    var other = across[((3 * triangle) + corner)];

                    if ((other >= 0) && Fits(material: material, member: member, normal: normal, offset: offset, region: region, triangle: other)) { Take(triangle: other); }
                }
            }
            // A lone triangle merges with nothing: it keeps its own vertices and leaves them to another region. Every claim
            // since the marks is this region's.
            if (taken < 2) {
                regionOf[seed] = -2;
                for (var at = siteMark; (at < claimedSites.Length); at++) {
                    var place = claimedSites[at];

                    if (siteOther[place] == region) { siteOther[place] = -1; } else { siteRegion[place] = -1; }
                }
                for (var at = vertexMark; (at < claimedVertices.Length); at++) { vertexRegion[claimedVertices[at]] = -1; }
                claimedSites.Resize(length: siteMark, clear: false);
                claimedVertices.Resize(length: vertexMark, clear: false);
                continue;
            }
            planes.Add(item: Fitted(normal: normal, offset: offset, taken: queue.GetSpan()[..taken]));
        }
        if (planes.Count == 0) { return mesh; }

        var moved = RentedScope.Copy<Vector3>(mesh.Products, positions.Span);
        var turned = RentedScope.Copy<Vector3>(mesh.Products, normals.Span);

        for (var vertex = 0; (vertex < positions.Length); vertex++) {
            var place = site.Span[vertex];

            if (siteRegion[place] < 0) { continue; }

            var point = positions.Span[vertex];

            if (siteOther[place] >= 0) {
                // Fits took the second region where its seed plane met the first within reach. The fitted planes may
                // meet farther off, and then the position takes the first plane alone; every copy at it moves alike.
                if (Crease(first: planes[siteRegion[place]], second: planes[siteOther[place]], point: point, parallel: cosine, reach: (2f * distance)) is { } meet) {
                    moved.Span[vertex] = meet;
                    continue;
                }
            }

            var (normal, offset) = planes[siteRegion[place]];
            var off = (VectorFunctions.DotWide(first: normal, second: point) - offset);

            moved.Span[vertex] = new Vector3(x: ((float)(point.X - (off * normal.X))), y: ((float)(point.Y - (off * normal.Y))), z: ((float)(point.Z - (off * normal.Z))));
        }
        for (var at = 0; (at < indices.Length); at++) {
            if (regionOf[(at / 3)] >= 0) { turned.Span[(int)indices.Span[at]] = planes[regionOf[(at / 3)]].Normal; }
        }

        return new SdfMesh(indices: (mesh.LetsGoPlanes ? indices.ToArray() : indices), members: mesh.Members, normals: turned, positions: moved,
            triangleMaterials: (mesh.LetsGoPlanes ? materials.ToArray() : materials), vertexMembers: mesh.VertexMembers, influences: mesh.Influences) {
            BakeCell = mesh.BakeCell,
            Encloses = mesh.Encloses,
            Products = mesh.Products,
        };
    }

    // One merge's state: the triangles as a pool of three half-edges each (half-edge h runs from corner h to the next corner
    // of its triangle), their twins by vertex index, the region of each, and per vertex its alive triangles' count and one
    // half-edge leaving it.
    private sealed class Merger {
        private readonly SdfMesh m_mesh;
        // The mesh's planes, read while the caller's hold stands (Merge).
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
        private readonly Dictionary<long, float> m_chordError = [];
        private readonly List<(int A, int B, int C)> m_firstEars = [];
        private readonly List<int> m_firstRing = [];
        private readonly List<int> m_firstPolygon = [];
        private readonly List<int> m_firstOuter = [];

        // Scratch every removal reuses.
        private readonly List<int> m_ring = [];
        private readonly List<int> m_polygon = [];
        private readonly List<int> m_outer = [];
        private readonly List<(int A, int B, int C)> m_ears = [];
        private readonly Stack<int> m_flips = new();
        private int[] m_previous = [];
        private int[] m_following = [];
        private int[] m_outside = [];

        // The tables are rented through the scope the caller disposes; a rented array can be longer than asked for, so each
        // read is bounded by the vertex or triangle count.
        public Merger(in SdfMesh.Held held, RentedScope scope, float creaseTolerance) {
            var mesh = held.Mesh;

            m_mesh = mesh;
            m_creaseTolerance = creaseTolerance;
            m_positions = held.Positions;
            m_normals = held.Normals;
            m_indices = held.Indices;
            m_materials = held.TriangleMaterials;
            m_scope = scope;
            m_triangles = mesh.TriangleCount;

            var positions = m_positions.Span;
            var normals = m_normals.Span;
            var indices = m_indices.Span;
            var vertices = positions.Length;

            m_vertices = vertices;
            m_site = mesh.Sites();
            m_u = scope.Buffer<float>(length: vertices);
            m_w = scope.Buffer<float>(length: vertices);
            for (var vertex = 0; (vertex < vertices); vertex++) {
                // Every vertex a region holds carries the region's normal, so its plane coordinates are the region's.
                (m_u[vertex], m_w[vertex]) = Plane(normal: normals[vertex], position: positions[vertex]);
            }

            m_corners = scope.Buffer<int>(length: (3 * m_triangles));
            m_twins = scope.Buffer<int>(length: (3 * m_triangles));
            m_regionOf = scope.Buffer<int>(length: m_triangles);
            m_alive = scope.Buffer<bool>(length: m_triangles);
            m_degree = scope.Buffer<int>(length: vertices, clear: true);
            m_leave = scope.Buffer<int>(length: vertices, clear: true);
            for (var half = 0; (half < indices.Length); half++) {
                m_corners[half] = ((int)indices[half]);
                m_degree[m_corners[half]]++;
                m_leave[m_corners[half]] = half;
            }
            m_alive.GetSpan().Fill(value: true);
        }

        public SdfMesh Run() {
            Twins();
            if (!Regions()) { return m_mesh; }

            // The vertices are taken in a scattered order, so the holes removals leave stay a few vertices wide: in lattice
            // order each removal widens the last one's hole, and its ears and flips grow with it.
            var candidates = Candidates().GetSpan();

            candidates.Sort();
            foreach (var (_, vertex) in candidates) {
                Remove(vertex: vertex);
            }
            if (m_creaseTolerance > 0f) { DropCreases(); }

            return ((m_removedTriangles == 0) ? m_mesh : Build());
        }

        // Drops the straight creases' vertices (Merge's creaseTolerance), in passes until one drops none: a drop moves its
        // neighbours' chords, so a vertex refused beside one may be taken after it. Each pass takes the sites in the
        // scattered order Candidates uses, so a run's drops alternate rather than sweep.
        private void DropCreases() {
            var vertices = m_vertices;
            var first = m_scope.Buffer<int>(length: vertices);
            var second = m_scope.Buffer<int>(length: vertices);
            var order = m_scope.RentList<(uint Order, int Site)>(capacity: (vertices / 4));

            first.GetSpan().Fill(value: -1);
            second.GetSpan().Fill(value: -1);
            for (var vertex = 0; (vertex < vertices); vertex++) {
                if (m_degree[vertex] == 0) { continue; }

                var site = m_site.Span[vertex];

                if (first[site] < 0) {
                    first[site] = vertex;
                } else if (second[site] == -1) {
                    second[site] = vertex;
                    order.Add(item: (Scattered(index: site), site));
                } else {
                    // A third copy is a corner where more than two regions meet: it stays.
                    second[site] = -2;
                }
            }

            var sites = order.GetSpan();

            sites.Sort();
            for (var dropped = true; dropped;) {
                dropped = false;
                foreach (var (_, site) in sites) {
                    if ((second[site] < 0) || (m_degree[first[site]] == 0) || (m_degree[second[site]] == 0)) { continue; }
                    if (DropCrease(first: first[site], second: second[site])) {
                        second[site] = -1;
                        dropped = true;
                    }
                }
            }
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
            if (!Triangulate(polygon: CollectionsMarshal.AsSpan(list: m_firstPolygon))) { return false; }
            m_firstEars.Clear();
            m_firstEars.AddRange(collection: m_ears);
            FanPolygon(fan: m_ring, polygon: m_polygon, outer: m_outer);
            if (!Triangulate(polygon: CollectionsMarshal.AsSpan(list: m_polygon))) { return false; }

            Replace(ears: CollectionsMarshal.AsSpan(list: m_firstEars), outer: CollectionsMarshal.AsSpan(list: m_firstOuter), polygon: CollectionsMarshal.AsSpan(list: m_firstPolygon), ring: CollectionsMarshal.AsSpan(list: m_firstRing));
            Replace(ears: CollectionsMarshal.AsSpan(list: m_ears), outer: CollectionsMarshal.AsSpan(list: m_outer), polygon: CollectionsMarshal.AsSpan(list: m_polygon), ring: CollectionsMarshal.AsSpan(list: m_ring));
            Flip();
            m_chordError[CreaseKey(a: sites[start], b: sites[end])] = error;

            return true;
        }
        // The half-edges leaving a vertex whose triangles fan open about it, counter-clockwise from the one whose edge out
        // of the vertex no triangle shares to the one whose edge into it no triangle shares; false for a closed ring or a
        // vertex whose triangles do not make one fan.
        private bool OpenFan(int vertex, List<int> fan) {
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
            } while ((half >= 0) && (fan.Count < m_degree[vertex]));

            return ((half < 0) && (fan.Count == m_degree[vertex]));
        }
        private bool InRegion(List<int> fan, int region) {
            foreach (var half in fan) {
                if (m_regionOf[(half / 3)] != region) { return false; }
            }

            return true;
        }
        // The outline places either side of an open fan's vertex: the far end of its first triangle's open edge, and the
        // near end of its last triangle's.
        private (int Start, int End) Ends(List<int> fan) => (m_corners[Next(half: fan[0])], m_corners[Previous(half: fan[^1])]);
        // The polygon an open fan's removal leaves, from its first outline place round to its last, and the half-edge outside
        // each of its edges: the fan's outer edges' twins, and none across the chord that closes it.
        private void FanPolygon(List<int> fan, List<int> polygon, List<int> outer) {
            polygon.Clear();
            outer.Clear();
            foreach (var half in fan) {
                polygon.Add(item: m_corners[Next(half: half)]);
                outer.Add(item: m_twins[Next(half: half)]);
            }
            polygon.Add(item: m_corners[Previous(half: fan[^1])]);
            outer.Add(item: -1);
        }
        private float ChordError(int a, int b) => (m_chordError.TryGetValue(key: CreaseKey(a: a, b: b), value: out var error) ? error : 0f);
        private static long CreaseKey(int a, int b) => PackedIntPair.Pack(high: Math.Min(val1: a, val2: b), low: Math.Max(val1: a, val2: b));
        // A scattered order of indices: each times the golden ratio of 2^32 (Knuth's multiplicative hash), so a pass over a
        // lattice's vertices visits neighbours far apart.
        private static uint Scattered(int index) => unchecked(((uint)index) * 2654435761u);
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
        // each way; -1 at an open or non-manifold edge.
        private void Twins() {
            var vertices = m_vertices;
            var halves = (3 * m_triangles);
            var starts = m_scope.Buffer<int>(length: (vertices + 1), clear: true);

            for (var half = 0; (half < halves); half++) {
                starts[(m_corners[half] + 1)]++;
            }
            for (var vertex = 0; (vertex < vertices); vertex++) {
                starts[(vertex + 1)] += starts[vertex];
            }

            var outgoing = m_scope.Buffer<int>(length: halves);
            var filled = m_scope.Buffer<int>(length: vertices, clear: true);

            for (var half = 0; (half < halves); half++) {
                var from = m_corners[half];

                outgoing[(starts[from] + filled[from]++)] = half;
            }
            for (var half = 0; (half < halves); half++) {
                var from = m_corners[half];
                var to = m_corners[Next(half: half)];
                var twin = -1;
                var back = 0;
                var same = 0;

                for (var at = starts[to]; (at < starts[(to + 1)]); at++) {
                    if (m_corners[Next(half: outgoing[at])] == from) {
                        back++;
                        twin = outgoing[at];
                    }
                }
                for (var at = starts[from]; (at < starts[(from + 1)]); at++) {
                    same += ((m_corners[Next(half: outgoing[at])] == to) ? 1 : 0);
                }
                m_twins[half] = (((back == 1) && (same == 1) && (from != to)) ? twin : -1);
            }
        }
        // Grows the regions: from each triangle no region holds yet that may seed one, every triangle reachable across twins
        // that shades as it does and lies on its plane. False when no region holds two triangles.
        private bool Regions() {
            var positions = m_positions.Span;
            var normals = m_normals.Span;
            var materials = m_materials.Span;
            var members = m_mesh.VertexMembers.Span;
            var eligible = m_scope.Buffer<bool>(length: m_triangles);
            var queue = new Queue<int>();
            var regions = 0;
            var any = false;

            for (var triangle = 0; (triangle < m_triangles); triangle++) {
                var (a, b, c) = (m_corners[(3 * triangle)], m_corners[((3 * triangle) + 1)], m_corners[((3 * triangle) + 2)]);

                eligible[triangle] = (
                    Same(first: normals[a], second: normals[b]) &&
                    Same(first: normals[a], second: normals[c]) &&
                    (normals[a] != Vector3.Zero) &&
                    (members.IsEmpty || ((members[a] == members[b]) && (members[a] == members[c]))) &&
                    (m_mesh.Influences.IsEmpty || ((m_mesh.Influences.Span[a] == m_mesh.Influences.Span[b]) && (m_mesh.Influences.Span[a] == m_mesh.Influences.Span[c]))) &&
                    (Orient(a: a, b: b, c: c) > 0)
                );
            }

            m_regionOf.GetSpan().Fill(value: -1);
            for (var seed = 0; (seed < m_triangles); seed++) {
                if (!eligible[seed] || (m_regionOf[seed] >= 0)) { continue; }

                var anchor = positions[m_corners[(3 * seed)]];
                var normal = normals[m_corners[(3 * seed)]];
                var plane = new Plane3(Normal: normal, Offset: VectorFunctions.DotWide(first: normal, second: anchor), Scale: Math.Max(val1: 1.0, val2: Largest(point: anchor)));

                if (!OnPlane(plane: plane, positions: positions, triangle: seed)) { continue; }

                var region = regions++;
                var material = (materials.IsEmpty ? 0u : materials[seed]);
                var member = (members.IsEmpty ? SdfMesh.NoMember : members[m_corners[(3 * seed)]]);
                var size = 0;

                m_regionOf[seed] = region;
                queue.Enqueue(item: seed);
                while (queue.TryDequeue(result: out var triangle)) {
                    size++;
                    for (var corner = 0; (corner < 3); corner++) {
                        var twin = m_twins[((3 * triangle) + corner)];

                        if (twin < 0) { continue; }

                        var other = (twin / 3);

                        if (
                            !eligible[other] ||
                            (m_regionOf[other] >= 0) ||
                            ((materials.IsEmpty ? 0u : materials[other]) != material) ||
                            (!members.IsEmpty && (members[m_corners[(3 * other)]] != member)) ||
                            (!m_mesh.Influences.IsEmpty && (m_mesh.Influences.Span[m_corners[(3 * other)]] != m_mesh.Influences.Span[m_corners[(3 * seed)]])) ||
                            !Same(first: normals[m_corners[(3 * other)]], second: normal) ||
                            !OnPlane(plane: plane, positions: positions, triangle: other)
                        ) { continue; }
                        m_regionOf[other] = region;
                        queue.Enqueue(item: other);
                    }
                }
                any |= (size > 1);
            }

            return any;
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
        // that region naming the place, keyed by a scattered order.
        private OwnedBuffer<(uint Order, int Vertex)> Candidates() {
            const int None = -1;
            const int Blocked = -2;
            var vertices = m_vertices;
            var named = m_scope.Buffer<int>(length: vertices);
            var region = m_scope.Buffer<int>(length: vertices);
            var candidates = m_scope.RentList<(uint Order, int Vertex)>(capacity: (vertices / 2));

            named.GetSpan().Fill(value: None);
            for (var half = 0; (half < (3 * m_triangles)); half++) {
                var vertex = m_corners[half];
                var site = m_site.Span[vertex];
                var own = m_regionOf[(half / 3)];

                if ((own < 0) || ((named[site] != None) && ((named[site] != vertex) || (region[site] != own)))) {
                    named[site] = Blocked;
                } else if (named[site] == None) {
                    named[site] = vertex;
                    region[site] = own;
                }
            }
            for (var site = 0; (site < vertices); site++) {
                if ((named[site] >= 0) && (m_mesh.Influences.IsEmpty || !m_mesh.Influences.Span[named[site]].Blended)) { candidates.Add(item: (Scattered(index: named[site]), named[site])); }
            }

            return candidates;
        }
        // The half-edges leaving a vertex, counter-clockwise about it, when its triangles close one ring about it.
        private bool Ring(int vertex, List<int> ring) {
            var start = m_leave[vertex];
            var half = start;

            ring.Clear();
            do {
                ring.Add(item: half);
                half = m_twins[Previous(half: half)];
            } while ((half >= 0) && (half != start) && (ring.Count < m_degree[vertex]));

            return ((half == start) && (ring.Count == m_degree[vertex]) && (m_corners[start] == vertex));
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
            if (!Triangulate(polygon: CollectionsMarshal.AsSpan(list: m_polygon))) { return; }
            Replace(ears: CollectionsMarshal.AsSpan(list: m_ears), outer: CollectionsMarshal.AsSpan(list: m_outer), polygon: CollectionsMarshal.AsSpan(list: m_polygon), ring: CollectionsMarshal.AsSpan(list: m_ring));
            Flip();
        }
        // Whether a ring's triangles turn once about its vertex in their plane: a ring that winds twice is no hole to fill.
        private bool Turns(List<int> ring, int vertex) {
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
                m_previous = new int[(2 * count)];
                m_following = new int[(2 * count)];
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
            if (m_outside.Length < count) { m_outside = new int[(2 * count)]; }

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
        private void Flip() {
            while (m_flips.TryPop(result: out var half)) {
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
        }
        private void Link(int half, int twin) {
            m_twins[half] = twin;
            if (twin >= 0) { m_twins[twin] = half; }
        }
        // The merged mesh: the triangles alive in the pool, each in the place of a triangle its region held (so with that
        // triangle's material), in the pool's order, and the vertices they name, in theirs.
        private SdfMesh Build() {
            var materials = m_materials.Span;
            var positions = m_positions.Span;
            var normals = m_normals.Span;
            var members = m_mesh.VertexMembers.Span;
            var remaining = (m_triangles - m_removedTriangles);
            var indices = RentedScope.Allocate<uint>(m_mesh.Products, 3 * remaining);
            var triangleMaterials = RentedScope.Allocate<uint>(m_mesh.Products, materials.IsEmpty ? 0 : remaining);
            var remap = m_scope.Buffer<int>(length: m_vertices);
            var at = 0;

            remap.GetSpan().Fill(value: -1);
            for (var triangle = 0; (triangle < m_triangles); triangle++) {
                if (!m_alive[triangle]) { continue; }
                if (!materials.IsEmpty) { triangleMaterials.Span[at] = materials[triangle]; }
                for (var corner = 0; (corner < 3); corner++) {
                    indices.Span[((3 * at) + corner)] = ((uint)m_corners[((3 * triangle) + corner)]);
                    remap[m_corners[((3 * triangle) + corner)]] = 0;
                }
                at++;
            }

            var kept = 0;

            for (var vertex = 0; (vertex < m_vertices); vertex++) {
                if (remap[vertex] == 0) { remap[vertex] = kept++; }
            }

            var keptSites = RentedScope.Allocate<int>(m_mesh.Products, kept);
            var firstKept = m_scope.Buffer<int>(length: m_vertices);
            firstKept.GetSpan().Fill(value: -1);
            var keptPositions = RentedScope.Allocate<Vector3>(m_mesh.Products, kept);
            var keptNormals = RentedScope.Allocate<Vector3>(m_mesh.Products, kept);
            var keptMembers = RentedScope.Allocate<byte>(m_mesh.Products, members.IsEmpty ? 0 : kept);
            var keptInfluences = RentedScope.Allocate<SdfMeshInfluence>(m_mesh.Products, m_mesh.Influences.IsEmpty ? 0 : kept);

            for (var vertex = 0; (vertex < m_vertices); vertex++) {
                if (remap[vertex] < 0) { continue; }
                ref var site = ref firstKept[m_site.Span[vertex]];
                if (site < 0) { site = remap[vertex]; }
                keptSites.Span[remap[vertex]] = site;
                keptPositions.Span[remap[vertex]] = positions[vertex];
                keptNormals.Span[remap[vertex]] = normals[vertex];
                if (!members.IsEmpty) { keptMembers.Span[remap[vertex]] = members[vertex]; }
                if (keptInfluences.Length > 0) { keptInfluences.Span[remap[vertex]] = m_mesh.Influences.Span[vertex]; }
            }
            for (var index = 0; (index < indices.Length); index++) {
                indices.Span[index] = ((uint)remap[((int)indices.Span[index])]);
            }

            return new SdfMesh(indices: indices, members: m_mesh.Members, normals: keptNormals, positions: keptPositions, triangleMaterials: triangleMaterials, vertexMembers: keptMembers, influences: keptInfluences) { Products = m_mesh.Products, BakeCell = m_mesh.BakeCell, BakedSites = keptSites };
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

    // Writes, for each half-edge of an indexed triangle list (corner k of a triangle names its edge from corner k to the
    // next), the triangle across that edge when exactly two half-edges share it, whichever their directions, and -1
    // otherwise: the half-edges sorted by their unordered edge's packed key run together, and a run of two pairs. The
    // sort's scratch is the scope's.
    private static void PairEdges(ReadOnlySpan<uint> indices, Span<int> across, RentedScope scope) {
        var halves = indices.Length;
        var keys = scope.Buffer<long>(length: halves).GetSpan()[..halves];
        var order = scope.Buffer<int>(length: halves).GetSpan()[..halves];

        for (var half = 0; (half < halves); half++) {
            var from = indices[half];
            var to = indices[(((half % 3) == 2) ? (half - 2) : (half + 1))];

            keys[half] = PackedIntPair.Pack(high: ((int)Math.Min(val1: from, val2: to)), low: ((int)Math.Max(val1: from, val2: to)));
            order[half] = half;
        }
        across.Fill(value: -1);
        keys.Sort(items: order);
        for (var run = 0; (run < halves);) {
            var end = (run + 1);

            while ((end < halves) && (keys[end] == keys[run])) { end++; }
            if ((end - run) == 2) {
                across[order[run]] = (order[(run + 1)] / 3);
                across[order[(run + 1)]] = (order[run] / 3);
            }
            run = end;
        }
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
