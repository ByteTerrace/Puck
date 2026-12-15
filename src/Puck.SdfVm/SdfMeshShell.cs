using System.Numerics;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

/// <summary>Closes shared triangle sides on welded sites before the planar merge or a spatial cut.</summary>
public static class SdfMeshShell {
    /// <summary>Begins a resumable pass over the triangles of a material cut. The pass preserves
    /// their exterior edges and separates coincident diagonals. It splits a straight T at the
    /// existing site and leaves a missing surface open. All buffers stay owned by the caller.</summary>
    /// <param name="positions">The mesh vertices, extended in place as needed.</param>
    /// <param name="sites">The first vertex at each vertex's position.</param>
    /// <param name="indices">Three vertices per triangle, in winding order.</param>
    /// <param name="materials">One material per triangle.</param>
    /// <param name="normals">One shading normal per vertex.</param>
    /// <param name="triangleLimit">The caller's bound on the triangle count.</param>
    /// <param name="vertexLimit">The caller's bound on the vertex count.</param>
    /// <param name="allocator">The allocator for the incident lists.</param>
    /// <param name="owner">The owner of the working storage.</param>
    public static Puck.SignedDistance.Baking.SdfLatticeSteps Begin(OwnedBuffer<Vector3> positions, OwnedBuffer<int> sites,
        OwnedBuffer<uint> indices, OwnedBuffer<uint> materials, OwnedBuffer<Vector3> normals, long triangleLimit, long vertexLimit,
        IAllocator? allocator, IAllocationObserver? owner) =>
        new(Close(positions, sites, indices, materials, normals, triangleLimit, vertexLimit, allocator, owner));

    internal static Puck.SignedDistance.Baking.SdfLatticeSteps BeginRecode(OwnedBuffer<Vector3> positions,
        OwnedBuffer<int> sites, IAllocator? allocator, IAllocationObserver? owner) =>
        new(Recode(positions, sites, allocator, owner));

    private static IEnumerable<bool> Recode(OwnedBuffer<Vector3> positions, OwnedBuffer<int> sites,
        IAllocator? allocator, IAllocationObserver? owner) {
        using var heads = OwnedBuffer<int>.OfLength(allocator, positions.Length, true, owner);
        using var links = OwnedBuffer<int>.OfLength(allocator, positions.Length, true, owner);
        foreach (var step in SeparateGridSites(positions, sites, heads, links)) { yield return step; }
    }

    private static IEnumerable<bool> SeparateGridSites(OwnedBuffer<Vector3> positions, OwnedBuffer<int> sites,
        OwnedBuffer<int> buckets, OwnedBuffer<int> chain) {
        var low = new Vector3(float.PositiveInfinity);
        var high = new Vector3(float.NegativeInfinity);
        for (var start = 0; start < positions.Length; start += 8192) {
            yield return false;
            var span = positions.GetSpan().Slice(start, Math.Min(8192, positions.Length - start));
            for (var i = 0; i < span.Length; i++) {
                var v = span[i];
                low = Vector3.Min(low, v);
                high = Vector3.Max(high, v);
            }
        }
        var grid = SdfMeshVertexGrid.Of(low, high);
        for (var start = 0; start < positions.Length; start += 2048) {
            yield return false;
            var end = Math.Min(start + 2048, positions.Length);
            for (var i = start; i < end; i++) {
                var site = sites[i];
                if (site != i) {
                    // Crease and material copies follow the first vertex at their site.
                    positions[i] = positions[site];
                    continue;
                }
                var v = positions[i];
                var coded = grid.Conform(v);
                var bucket = Bucket(coded);
                var other = Find(bucket, coded);
                if (other >= 0) {
                    // A material cut can put several distinct sites on one code, or on a
                    // neighbour that a previous crease already took. Keep looking along
                    // the separation axes while the move fits the 80 micrometre limit.
                    var delta = v - positions[other];
                    var remaining = Vector3.Abs(delta);
                    var placed = false;
                    for (var attempt = 0; attempt < 3 && !placed; attempt++) {
                        var axis = remaining.X >= remaining.Y ? 0 : 1;
                        if (remaining.Z > remaining[axis]) { axis = 2; }
                        if (remaining[axis] == 0f) { break; }
                        remaining[axis] = 0f;
                        placed = TryPlace(axis, Math.Sign(delta[axis]));
                    }
                    // The raw point itself may coincide with a previously shifted site.
                    for (var axis = 0; axis < 3 && !placed; axis++) {
                        if (delta[axis] == 0f) { placed = TryPlace(axis, 1) || TryPlace(axis, -1); }
                    }

                    bool TryPlace(int axis, int direction) {
                        var code = (int)grid.Code(v[axis], axis);
                        // Bound work even on a collapsed axis with many codes per float.
                        for (var step = 1; step <= 8; step++) {
                            var next = code + direction * step;
                            if (next < 0 || next > 2 * SdfMeshVertexGrid.CodeScale) { break; }
                            var candidate = v;
                            candidate[axis] = grid.Decode((uint)next, axis);
                            if (candidate[axis] <= low[axis] || candidate[axis] >= high[axis] ||
                                MathF.Abs(candidate[axis] - v[axis]) > 0.00008f) { break; }
                            var point = grid.Conform(candidate);
                            var slot = Bucket(point);
                            if (Find(slot, point) >= 0) { continue; }
                            bucket = slot;
                            positions[i] = candidate;
                            return true;
                        }
                        return false;
                    }
                }
                chain[i] = buckets[bucket];
                buckets[bucket] = i + 1;
            }
        }
        for (var start = 0; start < positions.Length; start += 8192) {
            yield return false;
            var size = Math.Min(8192, positions.Length - start);
            buckets.GetSpan().Slice(start, size).Clear();
            chain.GetSpan().Slice(start, size).Clear();
        }

        int Bucket(Vector3 coded) => (int)(unchecked((uint)coded.GetHashCode()) % (uint)buckets.Length);
        int Find(int bucket, Vector3 coded) {
            for (var at = buckets[bucket] - 1; at >= 0; at = chain[at] - 1) {
                if (grid.Conform(positions[at]) == coded) { return at; }
            }
            return -1;
        }
    }

    private static IEnumerable<bool> Close(OwnedBuffer<Vector3> positions, OwnedBuffer<int> sites,
        OwnedBuffer<uint> indices, OwnedBuffer<uint> materials, OwnedBuffer<Vector3> normals, long triangleLimit, long vertexLimit,
        IAllocator? allocator, IAllocationObserver? owner) {
        using var heads = new OwnedBuffer<int>(allocator, owner);
        using var links = new OwnedBuffer<int>(allocator, owner);
        using var seen = new OwnedBuffer<int>(allocator, owner);
        using var repeats = new OwnedBuffer<(int A, int B)>(allocator, owner);
        using var boundary = new OwnedBuffer<int>(allocator, owner);
        heads.Resize(positions.Length);
        seen.Resize(positions.Length);
        links.Resize(indices.Length, clear: false);

        // A pair of distinct creases can share an entire edge after vertex coding. Keep the
        // sites distinct before checking their fans. The two per-site tables are still free.
        foreach (var step in SeparateGridSites(positions, sites, heads, seen)) { yield return step; }

        for (var start = 0; start < indices.Length; start += 8192) {
            yield return false;
            var end = Math.Min(indices.Length, start + 8192);
            var first = heads.GetSpan();
            var corners = indices.GetSpan();
            var siteOf = sites.GetSpan();
            var next = links.GetSpan();
            for (var half = start; half < end; half++) {
                ref var head = ref first[siteOf[(int)corners[half]]];
                next[half] = head;
                head = half + 1;
            }
        }
        for (var start = 0; start < heads.Length; start += 1024) {
            yield return false;
            var end = Math.Min(heads.Length, start + 1024);
            var first = heads.GetSpan();
            var corners = indices.GetSpan();
            var siteOf = sites.GetSpan();
            var next = links.GetSpan();
            var marks = seen.GetSpan();
            for (var site = start; site < end; site++) {
                var odd = 0;
                for (var h = first[site] - 1; h >= 0; h = next[h] - 1) {
                    var to = siteOf[(int)corners[Next(h)]];
                    if (site < to) {
                        if (marks[to] == site + 1) { repeats.Add((site, to)); }
                        marks[to] = site + 1;
                    }
                    // Every side of a closed fan appears once incoming and once outgoing.
                    odd ^= to ^ siteOf[(int)corners[Previous(h)]];
                }
                if (odd != 0) { boundary.Add(site); }
            }
        }
        seen.Free();

        for (var i = 0; i < repeats.Length; i++) {
            if ((i & 63) == 0) { yield return false; }
            Separate(repeats[i].A, repeats[i].B);
        }
        for (var i = 0; i < boundary.Length; i++) {
            if ((i & 63) == 0) { yield return false; }
            var a = boundary[i];
            for (var ab = heads[a] - 1; ab >= 0; ab = links[ab] - 1) {
                var b = Site(Next(ab));
                if (Single(ab)) { Stitch(ab, a, b); }
            }
        }

        static int Next(int h) => h % 3 == 2 ? h - 2 : h + 1;
        static int Previous(int h) => h % 3 == 0 ? h + 2 : h - 1;
        int Site(int half) => sites[(int)indices[half]];
        void Link(int h) {
            ref var first = ref heads[Site(h)];
            links[h] = first;
            first = h + 1;
        }
        void Replace(int h, uint vertex) {
            var site = Site(h);
            ref var link = ref heads[site];
            while (link != h + 1) { link = ref links[link - 1]; }
            link = links[h];
            indices[h] = vertex;
            Link(h);
        }
        bool Has(int from, int to, int except = -1) {
            for (var h = heads[from] - 1; h >= 0; h = links[h] - 1) {
                if (h != except && Site(Next(h)) == to) { return true; }
            }
            return false;
        }
        bool Single(int h) {
            var a = Site(h);
            var b = Site(Next(h));
            return a != b && !Has(a, b, h) && !Has(b, a);
        }
        void Separate(int a, int b) {
            var best = float.NegativeInfinity;
            var left = -1;
            var right = -1;
            var u = positions[a];
            var v = positions[b];
            var edge = v - u;
            var count = 0;
            var reverse = 0;
            for (var ba = heads[b] - 1; ba >= 0; ba = links[ba] - 1) {
                if (Site(Next(ba)) == a) { reverse++; }
            }
            if (reverse < 2 || edge.LengthSquared() == 0f) { return; }
            var bestTurn = float.NegativeInfinity;
            var firstHalf = -1;
            var secondHalf = -1;
            var wedge = Vector3.Zero;
            var axis = Vector3.Normalize(edge);
            for (var ab = heads[a] - 1; ab >= 0; ab = links[ab] - 1) {
                if (Site(Next(ab)) != b) { continue; }
                count++;
                var c = Site(Previous(ab));
                var x = positions[c];
                for (var ba = heads[b] - 1; ba >= 0; ba = links[ba] - 1) {
                    if (Site(Next(ba)) != a) { continue; }
                    var d = Site(Previous(ba));
                    if (c == d) { continue; }
                    var y = positions[d];

                    // Two distinct sheets can touch along a whole edge. The two adjacent
                    // half-planes bound a wedge in the plane normal to the edge.
                    var p = x - u - Vector3.Dot(x - u, axis) * axis;
                    var q = y - u - Vector3.Dot(y - u, axis) * axis;
                    var radius = MathF.Min(p.Length(), q.Length());
                    if (!(radius > 0)) { continue; }
                    var px = Vector3.Normalize(p);
                    var qx = Vector3.Normalize(q);
                    var turn = Vector3.Dot(px, qx);
                    if (turn > bestTurn && turn > -0.99999f) {
                        (bestTurn, firstHalf, secondHalf) = (turn, ab, ba);
                        wedge = Vector3.Normalize(px + qx) * MathF.Min(0.00008f, 0.03125f * MathF.Min(radius, edge.Length()));
                    }
                    if (materials[ba / 3] != materials[ab / 3] || Has(c, d) || Has(d, c)) { continue; }
                    // ABC, BAD become ADC, BCD. Prefer the flattest, most local pair.
                    var normal = Vector3.Cross(edge, x - y);
                    var first = Vector3.Cross(y - u, x - u);
                    var second = Vector3.Cross(x - v, y - v);
                    if (Vector3.Dot(normal, first) <= 0 || Vector3.Dot(normal, second) <= 0) { continue; }
                    if (!(normal.LengthSquared() > 0f)) { continue; }
                    var distortion = Vector3.Cross(edge, x - u);
                    var distance = MathF.Abs(Vector3.Dot(distortion, y - u));
                    var score = -distance / normal.Length();
                    if (score < -0.00008f) { continue; }
                    if (score > best) { (best, left, right) = (score, ab, ba); }
                }
            }
            if (count < 2) { return; }
            if (left >= 0) {
                Replace(Next(left), indices[Previous(right)]);
                Replace(Next(right), indices[Previous(left)]);
                return;
            }
            if (firstHalf < 0 || indices.Length / 3 + 2 > triangleLimit || positions.Length + 2 > vertexLimit) { return; }
            var middle = (u + v) * 0.5f;
            var point = middle + wedge;
            if (point == middle || point == u || point == v) { return; }
            var shared = positions.Length;
            // Bound the separation to 80 micrometres and keep each face's material and
            // interpolated corner normal. Both halves use the same new geometric site.
            Split(firstHalf, Add(firstHalf));
            Split(secondHalf, Add(secondHalf));

            uint Add(int h) {
                var normal = normals[(int)indices[h]] + normals[(int)indices[Next(h)]];
                normals.Add(normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : normals[(int)indices[h]]);
                positions.Add(point);
                sites.Add(shared);
                heads.Add(0);
                return (uint)(positions.Length - 1);
            }
        }
        void Stitch(int ab, int a, int b) {
            var u = positions[a];
            var v = positions[b];
            var e = v - u;
            var length = e.LengthSquared();
            if (length == 0 || indices.Length / 3 >= triangleLimit) { return; }
            for (var bm = heads[b] - 1; bm >= 0; bm = links[bm] - 1) {
                if (!Single(bm)) { continue; }
                var m = Site(Next(bm));
                var c = Site(Previous(ab));
                if (m == c || !Has(m, a) || Has(a, m) || Has(m, c) || Has(c, m)) { continue; }
                var relative = positions[m] - u;
                var along = Vector3.Dot(e, relative) / length;
                if (along <= 0 || along >= 1 || (relative - e * along).LengthSquared() > length * 1e-8f) { continue; }
                Split(ab, indices[Next(bm)]);
                return;
            }
        }
        void Split(int ab, uint vertex) {
            var old = indices.Length;
            indices.Add(vertex);
            indices.Add(indices[Next(ab)]);
            indices.Add(indices[Previous(ab)]);
            materials.Add(materials[ab / 3]);
            links.Resize(indices.Length, clear: false);
            Replace(Next(ab), vertex);
            for (var h = old; h < indices.Length; h++) { Link(h); }
        }
    }
}
