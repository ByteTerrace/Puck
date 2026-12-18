using Puck.Abstractions.Jobs;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.SignedDistance.Queries;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Puck.SignedDistance.Baking;

/// <summary>A contoured surface in world space: a vertex per surface patch of each crossed cell, with its normal, and a
/// quad per sign-changing lattice edge, wound counter-clockwise seen from outside, with the material the field reported at
/// the edge's outside end, whose nearest shape is the one the edge crosses. A quad whose last two vertices are one vertex
/// is a triangle; any other splits into two triangles along its first diagonal, its first vertex to its third: the
/// diagonal whose triangles face out along the quad's lattice edge (<see cref="QuadAxes"/>) where only one's do, else
/// the one whose triangles turn least from the normals of their corners that lie on no crease.</summary>
/// <param name="Positions">Three floats per vertex.</param>
/// <param name="Normals">Three floats per vertex: the unit outward normal.</param>
/// <param name="Quads">Four vertex indices per quad.</param>
/// <param name="QuadMaterials">One material per quad.</param>
public sealed partial record SdfContour(Memory<float> Positions, Memory<float> Normals, Memory<int> Quads, Memory<int> QuadMaterials) {
    private Memory<float> m_positions = Positions;
    private Memory<int> m_quads = Quads;

    /// <summary>Gets the counted position plane, independent of its backing buffer's capacity.</summary>
    public Memory<float> Positions { get => m_positions; init { m_positions = value; VertexCount = (value.Length / 3); } }
    /// <summary>Gets the counted quad plane, independent of its backing buffer's capacity.</summary>
    public Memory<int> Quads { get => m_quads; init { m_quads = value; QuadCount = (value.Length / 4); } }

    /// <summary>Gets the quads.</summary>
    public int QuadCount { get; private init; } = (Quads.Length / 4);
    /// <summary>Gets the vertices.</summary>
    public int VertexCount { get; private init; } = (Positions.Length / 3);

    /// <summary>Gets, per vertex, whether it lies on a crease or corner of the surface, a point where crossings that turn
    /// apart by more than thirty degrees meet; empty when the contour records none. A vertex
    /// <see cref="SplitAtCreases"/> appends records none.</summary>
    public Memory<bool> Features { get; init; }
    /// <summary>Gets, per vertex, whether the contour placed it where no crossing pins it to the surface: drawn by its
    /// crossings' tangent planes away from their mean (to a crease, or to the point the planes of a face rounded within the
    /// cell share, proud of the rounding), or merged from a refined cell's fine vertices, which interpolate the cell's
    /// coarse corners. Empty when the contour records none. A vertex <see cref="SplitAtCreases"/> appends records
    /// none.</summary>
    public Memory<bool> Solved { get; init; }
    /// <summary>Gets whether each vertex lies beside a sharp convex (-1) or concave (1) crease, on a gap's closing
    /// line (2), or neither (0). A vertex <see cref="SplitAtCreases"/> appends records none.</summary>
    public Memory<sbyte> Beside { get; init; }
    /// <summary>Gets, per quad, the lattice edge the quad crosses as a signed axis (<see cref="SdfContourFacing.Axis"/>):
    /// the direction its triangles face out along. Empty for a contour that records none, whose quads are then judged by
    /// their vertices' normals.</summary>
    public Memory<sbyte> QuadAxes { get; init; }
    /// <summary>Gets, per vertex, three components: the way the lattice says the vertex's surface patch faces
    /// (<see cref="SdfContourFacing.Patch"/>), which judges a triangle lying edge-on to its quad's lattice edge. Empty for
    /// a contour that records none. A vertex <see cref="SplitAtCreases"/> appends records none.</summary>
    public Memory<float> Patches { get; init; }
    /// <summary>Gets whether the optional feature plane is present.</summary>
    public bool HasFeatures => !Features.IsEmpty;
    /// <summary>Gets whether the optional solved plane is present.</summary>
    public bool HasSolved => !Solved.IsEmpty;
    /// <summary>Gets whether the optional beside plane is present.</summary>
    public bool HasBeside => !Beside.IsEmpty;
    /// <summary>Gets whether the optional lattice-edge plane is present.</summary>
    public bool HasQuadAxes => !QuadAxes.IsEmpty;
    /// <summary>Gets whether the optional patch-facing plane is present.</summary>
    public bool HasPatches => !Patches.IsEmpty;

    internal RentedScope? Products { get; init; }

    internal const sbyte ClosingSeam = 2;

    // A lifted chamfer's corner meets its neighboring bevel at 31.4 degrees, although the bevel meets the main face at
    // 45. Leave room below that smaller turn for sampled triangle normals; using 32 blended the corner across its rim.
    private const double CreaseDegrees = 25.0;

    /// <summary>Gets the cosine of the turn between two facings past which they are a crease's two sides.
    /// <see cref="SplitAtCreases"/> splits a vertex at it, and a later stage that asks whether two normals of the
    /// finished contour lie across a crease compares against the same value.</summary>
    public static double CreaseCosine { get; } = Math.Cos(d: double.DegreesToRadians(degrees: CreaseDegrees));

    // The longest quad edge Finished welds, in the contour's finest cells: past the few hundredths of a cell a row beside
    // a crease stands off it and the crowding where creases meet, short of moving a surface a fraction of a cell the
    // lattice resolves.
    private const float WeldCells = 0.15f;
    // The cosine of the most a quad that survives a weld may turn (Weld): fifteen degrees.
    private const float WeldTurnCosine = 0.966f;

    /// <summary>Selects each quad's outward-facing diagonal from its current vertex positions and normals. Call again
    /// after changing positions, before <see cref="SplitAtCreases"/> freezes the per-face normals.</summary>
    /// <param name="workspace">The workspace owner charged for the selection's native scratch, or null for unmetered work.</param>
    /// <param name="allocator">The native allocator the scratch comes from, or <see langword="null"/> for the process's.</param>
    public void SelectDiagonals(IAllocationObserver? workspace = null, IAllocator? allocator = null) => SdfSampledLattice.SelectDiagonals(allocator: allocator, contour: this, workspace: workspace);
    /// <summary>Returns the contour its material cut takes, once its vertices stand where they will: welded where two
    /// vertices lie nearer than a cell resolves (<see cref="Weld"/>), each quad split along its outward diagonal
    /// (<see cref="SelectDiagonals"/>), and split at its creases (<see cref="SplitAtCreases"/>).</summary>
    /// <param name="cell">The contour's finest cell along each axis, in its frame's units.</param>
    /// <param name="workspace">The workspace owner charged for the stages' native scratch, or null for unmetered work.</param>
    /// <returns>The finished contour.</returns>
    /// <param name="allocator">The native allocator the working lists come from, so a background bake's scratch never reaches the collector, or <see langword="null"/> for the process's.</param>
    public SdfContour Finished(Vector3 cell, IAllocationObserver? workspace = null, IAllocator? allocator = null) {
        using var finishing = BeginFinish(cell, workspace, allocator);

        while (!finishing.Advance(budget: WorkBudget.Unbounded)) { }
        return finishing.Take();
    }
    public SdfContourExtraction BeginFinish(Vector3 cell, IAllocationObserver? workspace = null, IAllocator? allocator = null,
        SdfFieldEvaluator? field = null) {
        var result = new StrongBox<SdfContour?>();
        var phase = "weld";

        return new SdfContourExtraction(contour: result, steps: Steps(), phase: () => phase);

        IEnumerable<bool> Steps() {
            var interim = new StrongBox<SdfContour?>();

            foreach (var _ in WeldSteps(distance: (WeldCells * VectorFunctions.MinComponent(value: cell)), workspace: workspace, allocator: allocator, output: interim)) { yield return false; }
            var welded = interim.Value!;

            phase = "diagonals";
            foreach (var _ in SdfSampledLattice.DiagonalSteps(contour: welded, workspace: workspace, allocator: allocator, helpersIdle: null, welded: !ReferenceEquals(objA: this, objB: welded))) { yield return false; }
            phase = "creases";
            foreach (var _ in welded.CreaseSteps(workspace: workspace, allocator: allocator, output: interim, field: field, cell: VectorFunctions.MinComponent(value: cell))) { yield return false; }
            result.Value = interim.Value;
        }
    }
    /// <summary>Returns the contour with each pair of vertices a quad's edge joins nearer than
    /// <paramref name="distance"/> welded into one vertex, shortest first: the vertices of neighbouring cells that the
    /// lattice cannot tell apart, as where a row of cells beside a crease places its vertices a few hundredths of a cell
    /// off the crease's own row, or where several cells crowd the point two creases meet. The vertex a crossing pins to a
    /// crease (<see cref="Features"/>) or on a closing line (<see cref="Beside"/>) keeps its place and takes the other.
    /// Two of one kind meet at their midpoint. A quad the weld closes to a triangle stays one, and a quad it closes to fewer corners goes. A
    /// weld is refused where it would join two quad corners that do not share an edge, join two vertices with a
    /// neighbour that no triangle between them holds (the link condition, which keeps the surface manifold), or turn a
    /// quad that faces out along its lattice edge (<see cref="SdfContourFacing.Splits"/>) so that neither split
    /// does.</summary>
    /// <param name="distance">The longest edge welded, in the contour's units; zero or less welds nothing.</param>
    /// <param name="workspace">The workspace owner charged for the weld's native scratch, or null for unmetered work.</param>
    /// <returns>The welded contour with its unreferenced vertices dropped; this contour when nothing welds.</returns>
    /// <param name="allocator">The native allocator the working tables come from, so a background bake's scratch never reaches the collector, or <see langword="null"/> for the process's.</param>
    public SdfContour Weld(float distance, IAllocationObserver? workspace = null, IAllocator? allocator = null) {
        var result = new StrongBox<SdfContour?>();

        foreach (var _ in WeldSteps(allocator: allocator, distance: distance, output: result, workspace: workspace)) { }
        return result.Value!;
    }

    private IEnumerable<bool> WeldSteps(float distance, IAllocationObserver? workspace, IAllocator? allocator, StrongBox<SdfContour?> output) {
        var quadCount = QuadCount;
        var vertexCount = VertexCount;

        if (!(distance > 0f) || (quadCount == 0)) { output.Value = this; yield break; }

        var limit = (distance * distance);
        // Every short edge as each quad meets it; sorted, an edge two quads share is one entry, as a set would keep it.
        using var candidateList = new OwnedBuffer<(float Length, int A, int B)>(allocator: allocator, observer: workspace);
        var raw = new int[4];

        for (var first = 0; (first < quadCount); first += 256) {
            yield return false;
            var cornersOf = Quads.Span;
            var points = MemoryMarshal.Cast<float, Vector3>(span: Positions.Span);
            var end = Math.Min(val1: quadCount, val2: (first + 256));

            for (var quad = first; (quad < end); quad++) {
                var face = cornersOf.Slice(length: 4, start: (4 * quad));
                var count = ((face[2] == face[3]) ? 3 : 4);
                var a = face[0];

                for (var corner = 1; (corner <= count); corner++) {
                    var b = face[((corner == count) ? 0 : corner)];
                    var length = Vector3.DistanceSquared(value1: points[a], value2: points[b]);

                    if ((a != b) && (length < limit)) { candidateList.Add(item: (length, Math.Min(val1: a, val2: b), Math.Max(val1: a, val2: b))); }
                    a = b;
                }
            }
        }
        if (candidateList.Length == 0) { output.Value = this; yield break; }
        foreach (var _ in SdfDualContouring.Sort(allocator: allocator, observer: workspace, values: candidateList)) { yield return false; }

        using var positions = OwnedBuffer<float>.OfLength(allocator: allocator, clear: false, length: Positions.Length, observer: workspace);
        using var normals = OwnedBuffer<float>.OfLength(allocator: allocator, clear: false, length: Normals.Length, observer: workspace);
        using var patches = OwnedBuffer<float>.OfLength(allocator: allocator, clear: false, length: ((Patches.Length == (3 * vertexCount)) ? Patches.Length : 0), observer: workspace);
        using var features = Grown(allocator: allocator, flags: Features, length: vertexCount, workspace: workspace);
        using var solved = Grown(allocator: allocator, flags: Solved, length: vertexCount, workspace: workspace);
        using var beside = Grown(allocator: allocator, flags: Beside, length: vertexCount, workspace: workspace);
        using var parent = OwnedBuffer<int>.OfLength(allocator: allocator, clear: false, length: vertexCount, observer: workspace);
        using var starts = OwnedBuffer<int>.OfLength(allocator: allocator, clear: true, length: (vertexCount + 1), observer: workspace);

        Positions.Span.CopyTo(destination: positions.GetSpan());
        Normals.Span.CopyTo(destination: normals.GetSpan());
        if (patches.Length > 0) { Patches.Span.CopyTo(destination: patches.GetSpan()); }
        for (var vertex = 0; (vertex < vertexCount); vertex++) {
            if ((vertex & 255) == 0) { yield return false; }
            parent[vertex] = vertex;
        }
        for (var quad = 0; (quad < quadCount); quad++) {
            if ((quad & 255) == 0) { yield return false; }
            var count = RawCorners(corners: raw, quad: quad);

            for (var corner = 0; (corner < count); corner++) { starts[(raw[corner] + 1)]++; }
        }
        for (var vertex = 0; (vertex < vertexCount); vertex++) {
            if ((vertex & 255) == 0) { yield return false; }
            starts[(vertex + 1)] += starts[vertex];
        }

        using var incident = OwnedBuffer<int>.OfLength(allocator: allocator, clear: false, length: starts[vertexCount], observer: workspace);
        using var filled = OwnedBuffer<int>.OfLength(allocator: allocator, clear: true, length: vertexCount, observer: workspace);

        for (var quad = 0; (quad < quadCount); quad++) {
            if ((quad & 255) == 0) { yield return false; }
            var count = RawCorners(corners: raw, quad: quad);

            for (var corner = 0; (corner < count); corner++) { incident[(starts[raw[corner]] + filled[raw[corner]]++)] = quad; }
        }

        // A welded vertex's quads: the union of its parts', kept apart from the rows of the vertices no weld has reached.
        using var welded = new OwnedLongMap<(int Start, int Count)>(allocator, workspace);
        using var weldedQuads = new OwnedBuffer<int>(allocator, workspace);
        using var affected = new OwnedBuffer<int>(allocator, workspace);
        using var facing = new OwnedBuffer<bool>(allocator, workspace);
        using var areas = new OwnedBuffer<Vector3>(allocator, workspace);
        using var neighbours = new OwnedLongMap<byte>(allocator, workspace);
        using var allowed = new OwnedLongMap<byte>(allocator, workspace);
        var corners = new int[4];
        var any = false;

        // No path compression: a trial weld that is refused undoes its one link, which a compressed path would have copied.
        int Find(int vertex) {
            while (parent[vertex] != vertex) { vertex = parent[vertex]; }

            return vertex;
        }
        ReadOnlySpan<int> Around(int vertex) => (welded.TryGetValue(key: vertex, value: out var list) ? weldedQuads.AsSpan(length: list.Count, start: list.Start) : incident.AsSpan(start: starts[vertex], length: (starts[(vertex + 1)] - starts[vertex])));
        // A quad's distinct corners as the welds so far name them, in order around it.
        int Corners(int quad, Span<int> into) {
            var count = RawCorners(corners: raw, quad: quad);
            var kept = 0;

            for (var corner = 0; (corner < count); corner++) {
                var vertex = Find(vertex: raw[corner]);

                if ((kept == 0) || (into[(kept - 1)] != vertex)) { into[kept++] = vertex; }
            }
            if ((kept > 1) && (into[(kept - 1)] == into[0])) { kept--; }

            return kept;
        }
        // Whether a quad faces out as its lattice edge says, as the welds so far place its corners; a quad closed to
        // fewer than three corners, or a contour that records no lattice edges, passes.
        bool FacesOut(int quad) {
            var count = Corners(into: corners, quad: quad);

            if ((count < 3) || (quad >= QuadAxes.Length)) { return true; }
            if (count == 3) { corners[3] = corners[2]; }

            return (SdfContourFacing.Splits(axis: QuadAxes.Span[quad], patches: patches.GetSpan(), positions: positions.GetSpan(), quad: corners, normals: normals.GetSpan()) is not (false, false));
        }
        int Rank(int vertex) => (((beside[vertex] == ClosingSeam) || (features[vertex] && (beside[vertex] == 0))) ? 2 : (features[vertex] ? 1 : 0));
        // A quad's area normal about its corners as the welds so far place them (Newell's sum), zero for one closed to
        // fewer than three corners.
        Vector3 Facing(int quad) {
            var count = Corners(into: corners, quad: quad);
            var sum = Vector3.Zero;

            if (count < 3) { return sum; }
            for (var corner = 0; (corner < count); corner++) {
                var (p, q) = (corners[corner], corners[((corner + 1) % count)]);
                var (px, py, pz) = (positions[(3 * p)], positions[((3 * p) + 1)], positions[((3 * p) + 2)]);
                var (qx, qy, qz) = (positions[(3 * q)], positions[((3 * q) + 1)], positions[((3 * q) + 2)]);

                sum += new Vector3(x: ((py - qy) * (pz + qz)), y: ((pz - qz) * (px + qx)), z: ((px - qx) * (py + qy)));
            }

            return sum;
        }

        for (var edge = 0; (edge < candidateList.Length); edge++) {
            if ((edge & 31) == 0) { yield return false; }
            if ((edge != 0) && (candidateList[edge] == candidateList[(edge - 1)])) { continue; }
            var (_, first, second) = candidateList[edge];
            var (a, b) = (Find(vertex: first), Find(vertex: second));

            if ((a == b) || !(Vector3.DistanceSquared(value1: At(values: positions, vertex: a), value2: At(values: positions, vertex: b)) < limit)) { continue; }

            affected.Clear();
            foreach (var quad in Around(vertex: a)) { affected.Add(item: quad); }
            foreach (var quad in Around(vertex: b)) {
                if (!affected.GetSpan().Contains(value: quad)) { affected.Add(item: quad); }
            }

            // The link condition: every neighbour the two share is the third corner of a triangle between them.
            var adjacent = false;
            var crossed = false;

            neighbours.Clear();
            allowed.Clear();
            foreach (var quad in affected.GetSpan()) {
                var count = Corners(into: corners, quad: quad);

                var (at, bt) = (corners.AsSpan(length: count, start: 0).IndexOf(value: a), corners.AsSpan(length: count, start: 0).IndexOf(value: b));

                if ((at >= 0) && (bt >= 0)) {
                    var apart = Math.Abs(value: (at - bt));

                    if ((apart != 1) && (apart != (count - 1))) {
                        crossed = true;
                        break;
                    }
                    adjacent = true;
                    if (count == 3) { _ = allowed.TryAdd(key: corners[((3 - at) - bt)], value: 0); }
                }
                if (at >= 0) {
                    _ = neighbours.TryAdd(key: corners[((at + 1) % count)], value: 0);
                    _ = neighbours.TryAdd(key: corners[(((at + count) - 1) % count)], value: 0);
                }
            }
            if (crossed || !adjacent) { continue; }

            var linked = true;

            foreach (var quad in affected.GetSpan()) {
                var count = Corners(into: corners, quad: quad);
                var bt = corners.AsSpan(length: count, start: 0).IndexOf(value: b);

                if (bt < 0) { continue; }
                foreach (var next in ((ReadOnlySpan<int>)[corners[((bt + 1) % count)], corners[(((bt + count) - 1) % count)]])) {
                    if ((next != a) && neighbours.TryGetValue(key: next, value: out _) && !allowed.TryGetValue(key: next, value: out _)) { linked = false; }
                }
            }
            if (!linked) { continue; }

            facing.Clear();
            areas.Clear();
            foreach (var quad in affected.GetSpan()) {
                facing.Add(item: FacesOut(quad: quad));
                areas.Add(item: Facing(quad: quad));
            }

            var (rankA, rankB) = (Rank(vertex: a), Rank(vertex: b));
            var take = ((rankA == rankB) ? 0.5f : ((rankA > rankB) ? 0f : 1f));
            Span<float> held = [positions[(3 * a)], positions[((3 * a) + 1)], positions[((3 * a) + 2)]];
            Span<float> heldPatch = [0f, 0f, 0f];

            if (patches.Length > 0) { patches.AsSpan(length: 3, start: (3 * a)).CopyTo(destination: heldPatch); }

            for (var axis = 0; (axis < 3); axis++) {
                positions[((3 * a) + axis)] = (held[axis] + (take * (positions[((3 * b) + axis)] - held[axis])));
                if (patches.Length > 0) { patches[((3 * a) + axis)] += patches[((3 * b) + axis)]; }
            }
            parent[b] = a;

            var keeps = true;

            for (var index = 0; (index < affected.Length); index++) {
                if (facing[index] && !FacesOut(quad: affected[index])) {
                    keeps = false;
                    break;
                }

                // A quad that stays turns with its corners by no more than a weld of a sliver's width can: one that turns
                // further was small beside the move and folds against its neighbours.
                var after = Facing(quad: affected[index]);

                var (beforeLength, afterLength) = (areas[index].Length(), after.Length());

                if ((afterLength > 0f) && (beforeLength > 0f) && (Vector3.Dot(vector1: areas[index], vector2: after) < ((WeldTurnCosine * beforeLength) * afterLength))) {
                    keeps = false;
                    break;
                }
            }
            if (!keeps) {
                parent[b] = b;
                held.CopyTo(destination: positions.AsSpan(length: 3, start: (3 * a)));
                if (patches.Length > 0) { heldPatch.CopyTo(destination: patches.AsSpan(length: 3, start: (3 * a))); }
                continue;
            }

            any = true;
            welded.Set(key: a, value: (weldedQuads.Length, affected.Length));
            weldedQuads.AddRange(items: affected.GetSpan());
            _ = welded.Remove(key: b);
            if (take == 1f) {
                normals.AsSpan(length: 3, start: (3 * b)).CopyTo(destination: normals.AsSpan(length: 3, start: (3 * a)));
                (features[a], solved[a], beside[a]) = (features[b], solved[b], beside[b]);
            } else if (take == 0.5f) {
                var sum = new Vector3(x: (normals[(3 * a)] + normals[(3 * b)]), y: (normals[((3 * a) + 1)] + normals[((3 * b) + 1)]), z: (normals[((3 * a) + 2)] + normals[((3 * b) + 2)]));
                var length = sum.Length();

                if (length > 0f) {
                    (normals[(3 * a)], normals[((3 * a) + 1)], normals[((3 * a) + 2)]) = ((sum.X / length), (sum.Y / length), (sum.Z / length));
                }
                (features[a], solved[a], beside[a]) = ((features[a] || features[b]), (solved[a] || solved[b]), ((beside[a] == beside[b]) ? beside[a] : ((sbyte)0)));
            }
        }
        if (!any) { output.Value = this; yield break; }

        // The quads as the welds name them, and the vertices they still reference, renumbered in their original order.
        using var quads = new OwnedBuffer<int>(allocator: allocator, capacity: Quads.Length, observer: workspace);
        using var materials = new OwnedBuffer<int>(allocator: allocator, capacity: quadCount, observer: workspace);
        using var axes = new OwnedBuffer<sbyte>(allocator: allocator, capacity: QuadAxes.Length, observer: workspace);
        using var remap = OwnedBuffer<int>.OfLength(allocator: allocator, clear: false, length: vertexCount, observer: workspace);

        remap.AsSpan(length: vertexCount, start: 0).Fill(value: -1);
        for (var quad = 0; (quad < quadCount); quad++) {
            if ((quad & 255) == 0) { yield return false; }
            var count = Corners(into: corners, quad: quad);

            if (count < 3) { continue; }
            if (count == 3) { corners[3] = corners[2]; }
            for (var corner = 0; (corner < 4); corner++) {
                quads.Add(item: corners[corner]);
                remap[corners[corner]] = 0;
            }
            materials.Add(item: QuadMaterials.Span[quad]);
            if (quad < QuadAxes.Length) { axes.Add(item: QuadAxes.Span[quad]); }
        }

        var kept = 0;

        for (var vertex = 0; (vertex < vertexCount); vertex++) {
            if ((vertex & 255) == 0) { yield return false; }
            if (remap[vertex] == 0) { remap[vertex] = kept++; }
        }

        var quadArray = RentedScope.Copy<int>(scope: Products, values: quads.GetSpan());

        for (var corner = 0; (corner < quadArray.Length); corner++) {
            if ((corner & 255) == 0) { yield return false; }
            quadArray.Span[corner] = remap[quadArray.Span[corner]];
        }

        Memory<float> Compact(ReadOnlySpan<float> values) {
            var compact = RentedScope.Allocate<float>(scope: Products, length: (3 * kept));

            for (var vertex = 0; (vertex < vertexCount); vertex++) {
                if (remap[vertex] >= 0) { values.Slice(length: 3, start: (3 * vertex)).CopyTo(destination: compact.Span.Slice(start: (3 * remap[vertex]), length: 3)); }
            }

            return compact;
        }
        Memory<T> CompactFlags<T>(ReadOnlySpan<T> values, Memory<T> original) where T : unmanaged {
            if (original.IsEmpty) { return default; }

            var compact = RentedScope.Allocate<T>(scope: Products, length: kept);

            for (var vertex = 0; (vertex < vertexCount); vertex++) {
                if (remap[vertex] >= 0) { compact.Span[remap[vertex]] = values[vertex]; }
            }

            return compact;
        }

        output.Value = this with {
            Beside = CompactFlags(original: Beside, values: beside),
            Features = CompactFlags(original: Features, values: features),
            Normals = Compact(values: normals),
            Patches = ((patches.Length > 0) ? Compact(values: patches) : default),
            Positions = Compact(values: positions),
            QuadAxes = RentedScope.Copy<sbyte>(scope: Products, values: axes.GetSpan()),
            QuadMaterials = RentedScope.Copy<int>(scope: Products, values: materials.GetSpan()),
            VertexCount = kept,
            QuadCount = materials.Length,
            Quads = quadArray,
            Solved = CompactFlags(original: Solved, values: solved),
        };

        // Native values at a vertex each, cleared past those given.
        static OwnedBuffer<T> Grown<T>(Memory<T> flags, int length, IAllocator? allocator, IAllocationObserver? workspace) where T : unmanaged {
            var grown = OwnedBuffer<T>.OfLength(allocator: allocator, clear: false, length: length, observer: workspace);
            var given = Math.Min(val1: flags.Length, val2: length);

            flags.Span.Slice(length: given, start: 0).CopyTo(destination: grown.GetSpan());
            grown.AsSpan(start: given).Clear();

            return grown;
        }
    }
    // A quad's corners as its vertex indices name them: three where its last two are one vertex (a triangle), else four.
    private int RawCorners(int quad, Span<int> corners) {
        Quads.Span.Slice(length: 4, start: (4 * quad)).CopyTo(destination: corners);

        return ((corners[2] == corners[3]) ? 3 : 4);
    }

    /// <summary>Returns a vertex's position.</summary>
    /// <param name="vertex">The vertex's index.</param>
    /// <returns>The position.</returns>
    public Vector3 PositionOf(int vertex) => At(values: Positions.Span, vertex: vertex);
    /// <summary>Returns a vertex's normal.</summary>
    /// <param name="vertex">The vertex's index.</param>
    /// <returns>The normal, as the contour stores it.</returns>
    public Vector3 NormalOf(int vertex) => At(values: Normals.Span, vertex: vertex);

    // A vertex's three floats in an array of positions or normals.
    internal static Vector3 At(ReadOnlySpan<float> values, int vertex) => new(x: values[(3 * vertex)], y: values[((3 * vertex) + 1)], z: values[((3 * vertex) + 2)]);

    /// <summary>Returns the contour with its crease vertices split: a vertex two of whose quads face
    /// apart by more than 25 degrees gives each quad corner a vertex of its own at the same place, whose normal is the
    /// area-weighted facing of the vertex's quads within 25 degrees of that quad's, so a sharp edge shades as the two faces
    /// meeting at it rather than as a band of blended normals. Any other vertex gives such a vertex to the corners of the
    /// quads that face more than 25 degrees from its own normal: a vertex on a rounding narrower than its cell carries the
    /// rounding's normal, which the faces beyond it would otherwise blend across a cell. A quad folded against its own
    /// vertices' normals neither splits nor lends its facing. At a closing line the lattice can establish which way
    /// the face points because the shared vertex represents both walls.</summary>
    /// <param name="workspace">The workspace owner charged for the split's native scratch, or null for unmetered work.</param>
    /// <returns>The contour with the split vertices appended and its quads renumbered to them; this contour when nothing
    /// splits.</returns>
    /// <param name="allocator">The native allocator the working lists come from, so a background bake's scratch never reaches the collector, or <see langword="null"/> for the process's.</param>
    public SdfContour SplitAtCreases(IAllocationObserver? workspace = null, IAllocator? allocator = null) {
        var result = new StrongBox<SdfContour?>();

        foreach (var _ in CreaseSteps(workspace, allocator, result)) { }
        return result.Value!;
    }

    private const int LocalFan = 8;

    // A lattice vertex usually has four neighbours. Normalize each area normal once here, keeping the
    // original magnitude for the later weighted split. A smooth fan can still split at a narrow rounding
    // where one of its faces turns too far from the field normal.
    private static bool CheckFan(ReadOnlySpan<int> fan, ReadOnlySpan<Vector3> facings, ReadOnlySpan<float> normals,
        ReadOnlySpan<bool> features, int vertex, double cosine, ref bool maySplit) {
        Span<Vector3> units = stackalloc Vector3[LocalFan];
        var count = 0;

        foreach (var face in fan) {
            var facing = facings[face];

            if (!(facing.LengthSquared() > 0f)) { continue; }
            var next = Vector3.Normalize(value: facing);

            for (var previous = 0; (previous < count); previous++) {
                if (Vector3.Dot(vector1: units[previous], vector2: next) < cosine) {
                    maySplit = true;
                    return true;
                }
            }
            if (!maySplit && !((vertex < features.Length) && features[vertex]) &&
                !(Vector3.Dot(vector1: next, vector2: At(values: normals, vertex: vertex)) >= cosine)) { maySplit = true; }
            units[count++] = next;
        }
        return false;
    }
    private IEnumerable<bool> CreaseSteps(IAllocationObserver? workspace, IAllocator? allocator, StrongBox<SdfContour?> output,
        SdfFieldEvaluator? field = null, float cell = 0f) {
        var positions = Positions;
        var normals = Normals;
        var vertexCount = VertexCount;
        var cosine = CreaseCosine;

        // A quad at a crease vertex folded across the crease, its two triangles facing apart by more than the crease
        // angle (one on each face, as where a crease is shorter than a cell), shades as its two triangles: as one quad it
        // takes one side's normal at every corner, and its other triangle shades as a spike of that side on this one.
        // A folded quad produces two triangles. Count first so the destination planes are allocated once
        // and can be filled in order without resizing and copying the whole contour at a fold.
        using var folds = OwnedBuffer<bool>.OfLength(allocator: allocator, clear: false, length: QuadCount, observer: workspace);
        var quadCount = QuadCount;
        var axes = Math.Min(val1: QuadAxes.Length, val2: QuadCount);

        for (var start = 0; (start < QuadCount); start += 256) {
            yield return false;
            var points = MemoryMarshal.Cast<float, Vector3>(span: positions.Span);
            var faces = Quads.Span;
            var end = Math.Min(val1: QuadCount, val2: (start + 256));

            for (var quad = start; (quad < end); quad++) {
                var face = faces.Slice(length: 4, start: (4 * quad));

                folds[quad] = false;
                if (face[2] == face[3]) { continue; }
                var a = points[face[0]];
                var ac = (points[face[2]] - a);
                var first = Vector3.Cross(vector1: (points[face[1]] - a), vector2: ac);
                var second = Vector3.Cross(vector1: ac, vector2: (points[face[3]] - a));

                if ((first.LengthSquared() > 0f) && (second.LengthSquared() > 0f) && (Vector3.Dot(vector1: Vector3.Normalize(value: first), vector2: Vector3.Normalize(value: second)) < cosine)) {
                    folds[quad] = true;
                    quadCount++;
                    if (quad < QuadAxes.Length) { axes++; }
                }
            }
        }

        // Without a fold, keep the original plane for the fan. A smooth surface can leave it in place.
        var folded = (quadCount != QuadCount);
        var quads = (folded ? Plane<int>(count: (4 * quadCount)) : Quads);
        var materials = (folded ? Plane<int>(count: quadCount) : QuadMaterials);
        var axisList = (folded ? Plane<sbyte>(count: axes) : QuadAxes[..axes]);

        if (folded) {
            var next = 0;

            for (var quad = 0; (quad < QuadCount); quad++) {
                if ((quad & 255) == 255) { yield return false; }
                var source = Quads.Span.Slice(length: 4, start: (4 * quad));
                var offset = (4 * next);

                source.CopyTo(destination: quads.Span[offset..]);
                materials.Span[next] = QuadMaterials.Span[quad];
                if (quad < QuadAxes.Length) { axisList.Span[next] = QuadAxes.Span[quad]; }
                next++;
                if (!folds[quad]) { continue; }
                quads.Span[(offset + 3)] = source[2];
                quads.Span[(offset + 4)] = source[0];
                quads.Span[(offset + 5)] = source[2];
                quads.Span[(offset + 6)] = source[3];
                quads.Span[(offset + 7)] = source[3];
                materials.Span[next] = QuadMaterials.Span[quad];
                if (quad < QuadAxes.Length) { axisList.Span[next] = QuadAxes.Span[quad]; }
                next++;
            }
        }

        // The quads around each vertex, as compressed rows.
        using var starts = OwnedBuffer<int>.OfLength(allocator: allocator, clear: false, length: (vertexCount + 1), observer: workspace);

        for (var at = 0; (at <= vertexCount); at += 4096) {
            starts.AsSpan(start: at, length: Math.Min(val1: 4096, val2: ((vertexCount + 1) - at))).Clear();
            yield return false;
        }
        for (var start = 0; (start < quadCount); start += 128) {
            yield return false;
            var offsets = starts.GetSpan();
            var faces = quads.Span;
            var end = Math.Min(val1: quadCount, val2: (start + 128));

            for (var quad = start; (quad < end); quad++) {
                var face = faces.Slice(length: 4, start: (4 * quad));

                offsets[(face[0] + 1)]++;
                offsets[(face[1] + 1)]++;
                offsets[(face[2] + 1)]++;
                if (face[3] != face[2]) { offsets[(face[3] + 1)]++; }
            }
        }
        for (var vertex = 0; (vertex < vertexCount); vertex++) {
            if ((vertex & 255) == 0) { yield return false; }
            starts[(vertex + 1)] += starts[vertex];
        }

        using var around = OwnedBuffer<int>.OfLength(allocator: allocator, clear: false, length: starts[vertexCount], observer: workspace);
        using var filled = OwnedBuffer<int>.OfLength(allocator: allocator, clear: false, length: vertexCount, observer: workspace);

        for (var at = 0; (at < vertexCount); at += 4096) {
            starts.AsSpan(start: at, length: Math.Min(val1: 4096, val2: (vertexCount - at))).CopyTo(destination: filled.AsSpan(start: at));
            yield return false;
        }
        for (var start = 0; (start < quadCount); start += 128) {
            yield return false;
            var cursor = filled.GetSpan();
            var faces = quads.Span;
            var fan = around.GetSpan();
            var end = Math.Min(val1: quadCount, val2: (start + 128));

            for (var quad = start; (quad < end); quad++) {
                var face = faces.Slice(length: 4, start: (4 * quad));

                fan[cursor[face[0]]++] = quad;
                fan[cursor[face[1]]++] = quad;
                fan[cursor[face[2]]++] = quad;
                if (face[3] != face[2]) { fan[cursor[face[3]]++] = quad; }
            }
        }

        // Incident faces define the shading crease even when field correction cleared the QEF's feature flag. A normal
        // halfway between a chamfer's faces is less than the split angle from either face and cannot detect that crease.
        if (field is not null) {
            foreach (var _ in SdfContourRims.Settle(around: around, axes: axisList, cell: cell, contour: this, field: field, quads: quads, starts: starts)) { yield return false; }
        }

        using var facings = OwnedBuffer<Vector3>.OfLength(allocator: allocator, clear: false, length: quadCount, observer: workspace);

        for (var start = 0; (start < quadCount); start += 256) {
            yield return false;
            var points = MemoryMarshal.Cast<float, Vector3>(span: positions.Span);
            var directions = MemoryMarshal.Cast<float, Vector3>(span: normals.Span);
            var faces = quads.Span;
            var end = Math.Min(val1: quadCount, val2: (start + 256));

            for (var quad = start; (quad < end); quad++) {
                var corners = faces.Slice(length: 4, start: (4 * quad));

                var (ia, ib, ic, id) = (corners[0], corners[1], corners[2], corners[3]);
                var a = points[ia];
                var ac = (points[ic] - a);
                var facing = (Vector3.Cross(vector1: (points[ib] - a), vector2: ac) + Vector3.Cross(vector1: ac, vector2: (points[id] - a)));
                var outward = (((directions[ia] + directions[ib]) + directions[ic]) + directions[id]);
                var facesOut = (Vector3.Dot(vector1: facing, vector2: outward) > 0f);

                if (!facesOut && HasBeside && (quad < axisList.Length)) {
                    foreach (var vertex in corners) {
                        if (Beside.Span[vertex] != ClosingSeam) { continue; }
                        // A closing-line vertex represents both walls. Use the lattice orientation to decide whether
                        // a face that meets it can supply a shading normal for its side of the line.
                        facesOut = SdfContourFacing.Splits(axis: axisList.Span[quad], patches: Patches.Span, positions: positions.Span, quad: corners).First;
                        break;
                    }
                }
                facings[quad] = (facesOut ? facing : Vector3.Zero);
            }
        }

        using var creased = OwnedBuffer<bool>.OfLength(allocator: allocator, clear: false, length: vertexCount, observer: workspace);
        var visits = 0;
        var maySplit = false;

        for (var vertex = 0; (vertex < vertexCount); vertex++) {
            if ((vertex & 63) == 0) { yield return false; }
            // The incidence offsets are complete. Reuse their cursors as the heads of per-vertex split chains.
            filled[vertex] = -1;
            var from = starts[vertex];
            var to = starts[(vertex + 1)];

            if ((to - from) <= LocalFan) {
                creased[vertex] = CheckFan(fan: around.AsSpan(length: (to - from), start: from), facings: facings.GetSpan(), normals: normals.Span, features: Features.Span,
                    vertex: vertex, cosine: cosine, maySplit: ref maySplit);
                continue;
            }

            // A merged vertex can have an arbitrarily large fan. Keep its pair walk resumable.
            maySplit = true;
            creased[vertex] = false;
            for (var first = from; ((first < to) && !creased[vertex]); first++) {
                if (!(facings[around[first]].LengthSquared() > 0f)) { continue; }
                var one = Vector3.Normalize(value: facings[around[first]]);

                for (var second = (first + 1); (second < to); second++) {
                    if ((++visits & 255) == 0) { yield return false; }
                    var two = facings[around[second]];

                    if ((two.LengthSquared() > 0f) && (Vector3.Dot(vector1: one, vector2: Vector3.Normalize(value: two)) < cosine)) {
                        creased[vertex] = true;
                        break;
                    }
                }
            }
        }
        if (!folded) {
            if (!maySplit) { output.Value = this; yield break; }
            quads = Plane<int>(count: (4 * quadCount));
            for (var at = 0; (at < quads.Length); at += 4096) {
                Quads.Span.Slice(start: at, length: Math.Min(val1: 4096, val2: (quads.Length - at))).CopyTo(destination: quads.Span[at..]);
                yield return false;
            }
        }

        using var addedPositions = new OwnedBuffer<float>(allocator: allocator, observer: workspace);
        using var addedNormals = new OwnedBuffer<float>(allocator: allocator, observer: workspace);
        // A lowest quad only narrows the search: overlapping normal neighborhoods can share that quad without sharing
        // their other members, so reuse a split only when its complete neighborhood agrees. Each (vertex, lowest quad)
        // names the first of its splits, each split its members' run in `splitMembers` and the next split of its key.
        using var splitList = new OwnedBuffer<(int Start, int Count, int Vertex, int Next)>(allocator: allocator, observer: workspace);
        using var splitMembers = new OwnedBuffer<int>(allocator: allocator, observer: workspace);
        using var members = new OwnedBuffer<int>(allocator: allocator, observer: workspace);

        for (var quad = 0; (quad < quadCount); quad++) {
            if ((quad & 255) == 0) { yield return false; }
            var facing = facings[quad];

            if (!(facing.LengthSquared() > 0f)) { continue; }
            facing = Vector3.Normalize(value: facing);

            // A triangle lists its last vertex twice; both corners take one vertex.
            var triangle = (quads.Span[((4 * quad) + 3)] == quads.Span[((4 * quad) + 2)]);

            for (var corner = 0; (corner < 4); corner++) {
                var at = ((4 * quad) + corner);

                if ((corner == 3) && triangle) {
                    quads.Span[at] = quads.Span[(at - 1)];
                    continue;
                }

                var vertex = quads.Span[at];

                // Any other vertex splits off the corners of the quads that face more than the crease angle from its own
                // normal: it lies on a rounding narrower than its cell, where the field's normal turns, and those quads on
                // a face beyond the rounding, which would otherwise shade as a band of the rounding's normal a cell wide.
                if (!creased[vertex] && (Feature(vertex: vertex) || (Vector3.Dot(vector1: facing, vector2: At(values: normals.Span, vertex: vertex)) >= cosine))) { continue; }

                var sum = Vector3.Zero;

                members.Clear();

                for (var index = starts[vertex]; (index < starts[(vertex + 1)]); index++) {
                    if ((++visits & 255) == 0) { yield return false; }
                    var other = around[index];
                    var otherFacing = facings[other];

                    if (!(otherFacing.LengthSquared() > 0f) || (Vector3.Dot(vector1: Vector3.Normalize(value: otherFacing), vector2: facing) < cosine)) { continue; }
                    sum += otherFacing;
                    members.Add(item: other);
                }

                var head = filled[vertex];
                var split = -1;
                var last = -1;

                for (var candidate = head; (candidate >= 0); candidate = splitList[candidate].Next) {
                    if ((++visits & 255) == 0) { yield return false; }
                    var (start, count, splitVertex, _) = splitList[candidate];

                    last = candidate;
                    if (members.GetSpan().SequenceEqual(other: splitMembers.GetSpan().Slice(length: count, start: start))) {
                        split = splitVertex;
                        break;
                    }
                }
                if (split < 0) {
                    var normal = Vector3.Normalize(value: sum);

                    split = (vertexCount + (addedPositions.Length / 3));
                    // Appended at the end of its key's chain, so candidates are tried in the order they were made.
                    if (last < 0) { filled[vertex] = splitList.Length; } else { splitList[last].Next = splitList.Length; }
                    splitList.Add(item: (splitMembers.Length, members.Length, split, -1));
                    splitMembers.AddRange(items: members.GetSpan());
                    addedPositions.Add(item: positions.Span[(3 * vertex)]);
                    addedPositions.Add(item: positions.Span[((3 * vertex) + 1)]);
                    addedPositions.Add(item: positions.Span[((3 * vertex) + 2)]);
                    addedNormals.Add(item: normal.X);
                    addedNormals.Add(item: normal.Y);
                    addedNormals.Add(item: normal.Z);
                }
                quads.Span[at] = split;
            }
        }

        if ((addedPositions.Length == 0) && !folded) { output.Value = this; yield break; }

        // Only a fold changes the quads' own records and only a split adds vertices; an array neither touched stays this
        // contour's, as the flags and patches do.
        if (addedPositions.Length != 0) {
            var extendedPositions = Plane<float>(count: (positions.Length + addedPositions.Length));
            var extendedNormals = Plane<float>(count: (normals.Length + addedNormals.Length));

            foreach (var _ in Append(added: addedPositions, original: positions, result: extendedPositions)) { yield return false; }
            foreach (var _ in Append(added: addedNormals, original: normals, result: extendedNormals)) { yield return false; }
            positions = extendedPositions;
            normals = extendedNormals;
        }
        output.Value = this with {
            Normals = normals,
            Positions = positions,
            QuadAxes = axisList,
            QuadMaterials = materials,
            VertexCount = (vertexCount + (addedPositions.Length / 3)),
            QuadCount = quadCount,
            Quads = quads,
        };

        Memory<T> Plane<T>(int count) where T : unmanaged =>
            ((count == 0) ? default : ((Products is null) ? new T[count] : Products.Buffer<T>(count, clear: false).Memory));

        static IEnumerable<bool> Append(Memory<float> original, OwnedBuffer<float> added, Memory<float> result) {
            for (var at = 0; (at < original.Length); at += 4096) {
                original.Span.Slice(start: at, length: Math.Min(val1: 4096, val2: (original.Length - at))).CopyTo(destination: result.Span[at..]);
                yield return false;
            }
            for (var at = 0; (at < added.Length); at += 4096) {
                added.AsSpan(start: at, length: Math.Min(val1: 4096, val2: (added.Length - at))).CopyTo(destination: result.Span[(original.Length + at)..]);
                yield return false;
            }
        }
        bool Feature(int vertex) => ((vertex < Features.Length) && Features.Span[vertex]);
    }
}
/// <summary>An axis-aligned box of a sampled lattice's frame whose surface <see cref="SdfSampledLattice.Refine"/> contours
/// at a finer spacing than the lattice's own.</summary>
/// <param name="Low">The box's lowest corner.</param>
/// <param name="High">The box's highest corner.</param>
/// <param name="Factor">The fine cells along each axis of a coarse cell the box asks for, at least two; zero asks for the
/// refinement's own factor. A region asking for fewer than the refinement takes the fewest the refinement's own factor
/// divides into by a power of two that still reach it (<see cref="SdfSampledLattice.Refine"/>).</param>
/// <param name="Bound">Whether the box's field is only a lower bound on the distance away from its surface, as a glyph's is
/// past half its atlas's distance range (a constant band, then its cell's box): samples that hold such a field flat say
/// nothing of a feature between them, so every cell the surface can enter refines at the box's factor, not only the
/// cells whose samples show the surface turning.</param>
public readonly record struct SdfLatticeRegion(Vector3 Low, Vector3 High, int Factor = 0, bool Bound = false) {
    /// <summary>The oriented support of a gap whose opposing faces can cross a cell with equal corner signs.</summary>
    public (Vector3 Center, Vector3 Half, Quaternion Rotation, Vector3 Normal)? Gap { get; init; }
}
/// <summary>
/// A field sampled on a lattice whose spacing may differ per axis, as a GPU bake reads it back: each sample's value and
/// the material the field reported there, then the gradients the contour reads. <see cref="Contour"/> extracts its
/// surface by manifold dual contouring, placing each vertex by the tangent planes of
/// its crossings: each crossing is located along its edge before its gradient is measured, so its plane belongs to the
/// face that edge crosses rather than a different face nearer a linear estimate inside the solid. A sharp edge stays sharp at any cell
/// size. Where the edge lies up to half a cell past the cell that sees both its faces, in a neighbour that sees one, the
/// vertex of a straight edge reaches past its cell to it, and a curved convex edge moves onto the neighbour's vertex.
/// <para>Where the samples cannot resolve the surface, the lattice refines (<see cref="Refine"/>): a cell crossed by a
/// sheet or gap thinner than a cell along an axis, whether a sample caught it or it passed between two, and a cell two
/// separate sheets cross are sampled again at a finer spacing
/// and contoured at it, with the cells around them contoured at the fine spacing from their coarse corners so the mesh
/// stays closed where its resolution changes. Every other cell contours whole.</para>
/// <para>The lattice is answered in stages: <see cref="Refine"/> names the fine samples to measure and
/// <see cref="AnswerRefinement"/> takes their values, and where a cell a region alone refines measures in two rounds,
/// <see cref="RefineNear"/> names the second from the first's answers; <see cref="SurfaceRows"/> names the rows the contour reads, the
/// corners its vertex normals interpolate and the edges whose roots its tangent planes pass through, each searched whole
/// by the one rule the host and the bake kernel share (<see cref="SdfEdgeRoot"/>), and <see cref="AnswerSurface"/> takes
/// their answers. A sampled lattice's values come
/// from the GPU interpreter in floats, so its surface is presentation data that may differ between devices; nothing in it
/// reaches simulation state.</para>
/// </summary>
public sealed unsafe partial class SdfSampledLattice : IDisposable {
    // A refinement that would measure more fine samples than this is not taken: the lattice contours at its own spacing.
    /// <summary>The maximum measured fine samples of one lattice; also bounds its admission workspace.</summary>
    public const int MaxFineSamples = 4_000_000;

    // Gaps may request a finer grid than ordinary detail. Transition rings follow the surface (CrossFineRow).
    private const int MaxGapSplit = 32;
    // The share of a step across a line, at the line's own slope, the field may change by toward either neighbour before
    // a pair on the line lies beside a solid rather than either side of a sheet (SheetsBetween): a sheet tilted 45
    // degrees from the line changes the field by 0.71 of a step across it and stays a sheet; a line over a plate's top
    // falls by the whole step toward it, and a line a step out from a board's face rises by the step away from it.
    private const float AcrossChange = 0.75f;
    // How much less one diagonal's triangles must turn from their corners' normals than the other's for a quad to split
    // along it (SplitsAlongFirstDiagonal): below it, the two splits of a quad flat to within its normals' noise tie.
    private const double TurnTie = 1.0e-3;

    private readonly Vector3 m_origin;
    private readonly Vector3 m_cell;
    private readonly int m_samplesX;
    private readonly int m_samplesY;
    private readonly int m_samplesZ;
    // The samples, as their band stores them (SdfLatticeSamples): every read of a coarse sample goes through ValueAt and
    // MaterialAt, which answer a skipped block's fill, and every per-cell table is indexed by the band's cell numbering
    // (CellIndex). The samples are the caller's unless the lattice copied them from whole arrays (m_ownsSamples).
    private readonly SdfLatticeSamples m_samples;
    // The samples' reads, held in the lattice itself so a coarse read loads no more than its block's address and sample.
    private readonly SdfLatticeSamples.Reader m_reads;
    private readonly SdfLatticeBand m_band;
    private readonly bool m_ownsSamples;
    // The lattice's samples, counted whole, as the fine keys' range and the gradient listing's coarse indices take them.
    private readonly int m_count;
    // The coarse samples' gradients, block by block as the band numbers blocks: a block's slot in m_gradientBlocks, or -1
    // where no gradient of it was asked (its gradients read zero). Slots are taken where the gradient rows are listed
    // (ListGradientSamples), before any answer lands.
    private readonly int[] m_gradientSlots;
    private readonly OwnedBuffer<Vector3> m_gradientBlocks;

    private SdfLatticeAxes m_factors = SdfLatticeAxes.One;

    // The factor Refine was last asked for, zero until it is: a lattice Refine scanned and left whole has unit factors all
    // the same.
    private int m_asked;
    // A plan's choice (Plan), kept for RefinePlanned: whether one was made, the essential cells, each region cell's wanted
    // split, the thin split's reach, the two masks its splits traded (the chosen one named by m_planMeasured, null with no
    // choice), the split chosen and the ordinary split, and its count of fine samples.
    private bool m_planned;

    private readonly OwnedBuffer<bool> m_planEssential;
    private readonly OwnedBuffer<int> m_planStrides;
    // Per cell, the kinds of region holding it (Plan), a bit each: a gap region's (HeldByGap), which FineCauses counts
    // apart, and a bound region's (HeldByBound), whose field between its samples proves nothing a first round could narrow
    // by, so such a cell measures its whole split in one round.
    private readonly OwnedBuffer<byte> m_planHeld;

    private const byte HeldByGap = 1;
    private const byte HeldByBound = 2;
    private const byte HeldByPatches = 4;

    // Each gap region that holds a cell (Plan): its support and the box of cells, inclusive, it was tested over. The
    // second round measures every sub-cell of a two-round cell a gap region holds that a support meets (GapSubCells), since
    // only the support says where a gap thinner than the first round's spacing passes.
    private (GapSupport Support, (int X, int Y, int Z) Low, (int X, int Y, int Z) High)[] m_gapSupports = [];

    private readonly OwnedBuffer<byte> m_planThinSplit;
    private readonly OwnedBuffer<bool> m_planTrial;
    private readonly OwnedBuffer<bool> m_planChosen;

    private OwnedBuffer<bool>? m_planMeasured;
    private int m_planFactor;
    private int m_planOrdinary;
    private SdfLatticeAxes m_planFactors;
    private long m_planFine;
    private int m_gapRequests;
    private int m_gapPlans;
    // Division by the fine lattice's row length, its rows per slab and each axis's factor (FineCoordinates, FineCell).
    private ReciprocalDivisor32 m_byFineRow;
    private ReciprocalDivisor32 m_byFineColumn;
    private (ReciprocalDivisor32 X, ReciprocalDivisor32 Y, ReciprocalDivisor32 Z) m_byFactor;
    private int m_fineRowLength;
    private int m_fineColumnLength;

    private readonly OwnedBuffer<bool> m_measured;

    // The axes of a cell's edges that caught a sheet or gap thinner than the cell. CloseSheets reads the marked cells.
    // Bits 0..2 name the axes to refine. Bits 3..5 identify those where a sheet may hide air.
    private const int ContactShift = 3;

    private readonly OwnedBuffer<byte> m_thin;

    private bool m_hasThin;

    private readonly OwnedBuffer<bool> m_refined;

    // A certified rectangular patch of a closing plane is a single coarse contour block.
    // Store just its crossed cells, in the same sparse indexing as the refinement flags.
    private OwnedLongMap<(int X, int Y, int Z, SdfLatticeAxes Size)>? m_closingBlocks;

    // A cell names a block only when it measures samples. The block keeps its first grid and the position of its mask.
    private readonly OwnedBuffer<int> m_cellBlocks;
    private readonly OwnedBuffer<SlotBlock> m_blocks;
    private readonly OwnedBuffer<int> m_blockSlots;
    private readonly OwnedBuffer<ulong> m_nearWords;
    private readonly OwnedBuffer<int> m_nearPrefix;
    private readonly OwnedBuffer<SubCellSlots> m_nearTables;
    private readonly OwnedBuffer<int> m_nearSlots;

    private readonly record struct SlotBlock(int First, int Width, int Height, int GridShifts, int StrideShifts, int NearWord, bool AllNear, bool Protected) {
        public bool InterpolatesNear => ((NearWord >= 0) && !AllNear);
        public SdfLatticeAxes Stride => UnpackStride(packed: StrideShifts);
    }
    private readonly record struct SubCellSlots(int First, uint Places);

    // Per block, whether a gap region holds the cell, a bit each, kept from the plan for the second round (GapSubCells,
    // and FineCauses' gap count).
    private readonly OwnedBuffer<ulong> m_blockGaps;

    // Whether some cell waits for its second round (RefineNear), and the slot of the current round's first fine sample,
    // which AnswerRefinement's runs count from.
    private bool m_nearPending;

    // Index each issued point back into the round's shared sample slots. Certified points keep
    // their slot, so every neighbouring cell still sees one answer and one ordering.
    private readonly OwnedBuffer<int> m_roundSlots;

    private int m_roundStart;

    private readonly SampleKeys<long> m_fineKeys;
    private readonly OwnedBuffer<float> m_fineValues;
    private readonly OwnedBuffer<int> m_fineMaterials;
    private readonly OwnedBuffer<Vector3> m_fineGradients;
    private readonly OwnedBuffer<ulong> m_gradientAnswered;
    // Each issued gradient names a coarse sample in the original lattice, or the complement of a
    // measured fine slot. AnswerSurface can write directly to that slot without re-searching its holders.
    private readonly SampleKeys<int> m_gradientSamples;
    private readonly OwnedBuffer<long> m_crossingKeys;
    // The fine key of the low corner of each crossed fine cell of a refined cell, in the order CrossingEdges reads the
    // cells, which ListGradientSamples reads again rather than measuring every fine cell's corners a second time.
    private readonly OwnedBuffer<SdfCrossedCell> m_crossedFineCells;
    // A whole cell retains the corner signs selected by the crossing pass as its topology input.
    private readonly OwnedBuffer<(int Index, byte Mask)> m_crossedCoarseCells;
    // The round of points Refine or SurfaceRows last returned, with weight one, in one owned block the next of them
    // rewrites: a round's answers all land before the caller asks for the next.
    private readonly OwnedBuffer<Vector4> m_points;
    // The surface rows' edge rows (SdfEdgeRoot.EdgeRow), one a row of m_points, zero for a row searched for no root.
    private readonly OwnedBuffer<Vector4> m_surfaceEdges;

    private bool m_surfaceRowsReleased;
    // Global surface row at the start of the current pair of input vectors. The
    // gradient slots and crossing answers keep their global indices across windows.
    private int m_surfaceFirst, m_surfaceLength, m_surfaceAnswered;
    private bool m_crossingsPrepared;
    private bool m_crossingAnswersReady;

    private int m_gradientBlockCount = -1;

    // A crossing keeps its answer in sorted edge order. All cells touching the edge share the
    // normal and the decision whether the search found a usable plane.
    private readonly OwnedBuffer<CrossingData> m_crossingData;

    private struct CrossingData {
        public bool Closed;
        public bool Searched;
        public bool Measured;
        public bool RejectNormal;
        public bool HasNormal;
        public float Position;
        public Vector3 Normal;
    }

    // The measured fine samples a sheet thinner than the fine cell passed beside, and the value each reads (CloseSheets).
    // Per measured fine sample's slot, NaN for one CloseSheets left open; and how many it closed.
    private readonly OwnedBuffer<float> m_closedValues;

    private int m_closedCount;

    // Per fine key, whether FineInside has read the sample's sign, and that sign: one bit each.
    private readonly OwnedBuffer<ulong> m_signKnown;

    private bool m_cacheFineSigns = true;

    private readonly OwnedBuffer<ulong> m_signInside;
    // Three planes of a bit per coarse cell (MarkCells), each a row of cells along X in m_cellRowWords words, the rows in
    // Y then Z order: whether the cell's corners change sign; whether it is refined; and, of a refined cell, whether the
    // values its fine samples read may change sign, so a fine crossing may lie in it (kept a superset by CloseSample).
    private readonly OwnedBuffer<ulong> m_cellMarks;

    private int m_cellRowWords;
    // Whether every coarse and measured value MarkCells read is finite.
    private bool m_finiteValues;

    // Per refined cell a fine crossing may lie in (MarkCells' mixed plane), in index order: its sign blocks
    // (MarkSignBlocks).
    private readonly OwnedBuffer<SignBlocks> m_signBlocks;
    // The owner every native scratch table of the lattice's refinement and contour is charged to.
    private readonly IAllocationObserver? m_observer;
    // The native allocator the lattice's workspaces and its contour's scratch come from, or null for offline managed storage.
    private readonly IAllocator? m_allocator;

    /// <summary>Initializes a new instance of the <see cref="SdfSampledLattice"/> class.</summary>
    /// <param name="origin">The position of sample (0, 0, 0), in the frame the samples were taken in.</param>
    /// <param name="cell">The spacing between samples along each axis, in world units; each positive.</param>
    /// <param name="samplesX">The samples along X, at least two.</param>
    /// <param name="samplesY">The samples along Y, at least two.</param>
    /// <param name="samplesZ">The samples along Z, at least two.</param>
    /// <param name="values">One field value per sample, X fastest: negative inside. The lattice keeps the array.</param>
    /// <param name="materials">One material per sample. The lattice keeps the array.</param>
    /// <param name="allocator">Native workspace allocator, or null for offline managed storage.</param>
    /// <param name="observer">The owning job's byte account, or null for unmetered offline work.</param>
    /// <exception cref="ArgumentNullException"><paramref name="values"/> or <paramref name="materials"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An axis has fewer than two samples, a spacing is not positive, or an array's
    /// length does not match the lattice.</exception>
    public SdfSampledLattice(Vector3 origin, Vector3 cell, int samplesX, int samplesY, int samplesZ, ReadOnlyMemory<float> values, ReadOnlyMemory<int> materials, IAllocator? allocator = null, IAllocationObserver? observer = null)
        : this(allocator: allocator, cell: cell, observer: observer, origin: origin, owns: true, samples: Whole(allocator: allocator, materials: materials, observer: observer, samplesX: samplesX, samplesY: samplesY, samplesZ: samplesZ, values: values)) { }
    /// <summary>Initializes a new instance of the <see cref="SdfSampledLattice"/> class over a band's samples
    /// (<see cref="SdfLatticeSamples"/>): a block its band skipped reads its fill, and the lattice keeps state only for the
    /// cells its band keeps.</summary>
    /// <param name="origin">The position of sample (0, 0, 0), in the frame the samples were taken in.</param>
    /// <param name="cell">The spacing between samples along each axis, in world units; each positive.</param>
    /// <param name="samples">The samples, which the caller keeps and disposes after the lattice.</param>
    /// <param name="allocator">Native workspace allocator, or null for offline managed storage.</param>
    /// <param name="observer">The owning job's byte account, or null for unmetered offline work.</param>
    /// <exception cref="ArgumentNullException"><paramref name="samples"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A spacing is not positive.</exception>
    public SdfSampledLattice(Vector3 origin, Vector3 cell, SdfLatticeSamples samples, IAllocator? allocator = null, IAllocationObserver? observer = null)
        : this(allocator: allocator, cell: cell, observer: observer, origin: origin, owns: false, samples: samples) { }

    private static SdfLatticeSamples Whole(int samplesX, int samplesY, int samplesZ, ReadOnlyMemory<float> values, ReadOnlyMemory<int> materials, IAllocator? allocator, IAllocationObserver? observer) {
        if ((samplesX < 2) || (samplesY < 2) || (samplesZ < 2)) {
            throw new ArgumentException(message: "A lattice holds at least two samples along each axis.");
        }
        return SdfLatticeSamples.FromWhole(allocator: allocator, materials: materials.Span, observer: observer, samples: (samplesX, samplesY, samplesZ), values: values.Span);
    }

    private SdfSampledLattice(Vector3 origin, Vector3 cell, SdfLatticeSamples samples, bool owns, IAllocator? allocator, IAllocationObserver? observer) {
        ArgumentNullException.ThrowIfNull(argument: samples);
        if (!((cell.X > 0f) && (cell.Y > 0f) && (cell.Z > 0f))) {
            if (owns) { samples.Dispose(); }
            throw new ArgumentException(message: "A lattice's spacing is positive along each axis.", paramName: nameof(cell));
        }

        var (samplesX, samplesY, samplesZ) = samples.Band.Samples;

        m_observer = observer;
        m_allocator = allocator;
        m_origin = origin;
        m_cell = cell;
        m_samplesX = samplesX;
        m_samplesY = samplesY;
        m_samplesZ = samplesZ;
        m_count = ((samplesX * samplesY) * samplesZ);
        m_samples = samples;
        m_reads = samples.Reads;
        m_band = samples.Band;
        m_ownsSamples = owns;
        Divide(factor: SdfLatticeAxes.One);
        m_gradientSlots = new int[((m_band.Blocks.X * m_band.Blocks.Y) * m_band.Blocks.Z)];
        Array.Fill(array: m_gradientSlots, value: -1);
        m_gradientBlocks = new OwnedBuffer<Vector3>(allocator: allocator, observer: observer);
        m_closedValues = new OwnedBuffer<float>(allocator: allocator, observer: observer);
        m_signKnown = new OwnedBuffer<ulong>(allocator: allocator, observer: observer);
        m_cellBlocks = new OwnedBuffer<int>(allocator: allocator, observer: observer);
        m_blocks = new(allocator: allocator, observer: observer);
        m_nearPrefix = new(allocator: allocator, observer: observer);
        m_nearTables = new(allocator: allocator, observer: observer);
        m_nearSlots = new(allocator: allocator, observer: observer);
        m_nearWords = new OwnedBuffer<ulong>(allocator: allocator, observer: observer);
        m_blockGaps = new OwnedBuffer<ulong>(allocator: allocator, observer: observer);
        m_measured = new(allocator: allocator, observer: observer);
        m_thin = new(allocator: allocator, observer: observer);
        m_refined = new(allocator: allocator, observer: observer);
        m_fineKeys = new(allocator: allocator, observer: observer);
        m_roundSlots = new(allocator: allocator, observer: observer);
        m_gradientSamples = new(allocator: allocator, observer: observer);
        m_points = new(allocator: allocator, observer: observer);
        m_fineGradients = new(allocator, observer);
        m_gradientAnswered = new(allocator, observer);
        m_crossingData = new(allocator, observer);
        m_crossingKeys = new(allocator: allocator, observer: observer);
        m_crossedFineCells = new(allocator: allocator, observer: observer);
        m_crossedCoarseCells = new(allocator: allocator, observer: observer);
        m_surfaceEdges = new(allocator: allocator, observer: observer);
        m_fineValues = new OwnedBuffer<float>(allocator: allocator, observer: observer);
        m_blockSlots = new OwnedBuffer<int>(allocator: allocator, observer: observer);
        m_signInside = new OwnedBuffer<ulong>(allocator: allocator, observer: observer);
        m_cellMarks = new OwnedBuffer<ulong>(allocator: allocator, observer: observer);
        m_signBlocks = new OwnedBuffer<SignBlocks>(allocator: allocator, observer: observer);
        m_fineMaterials = new OwnedBuffer<int>(allocator: allocator, observer: observer);
        m_planEssential = new(allocator: allocator, observer: observer);
        m_planStrides = new(allocator: allocator, observer: observer);
        m_planHeld = new(allocator: allocator, observer: observer);
        m_planThinSplit = new(allocator: allocator, observer: observer);
        m_planTrial = new(allocator: allocator, observer: observer);
        m_planChosen = new(allocator: allocator, observer: observer);
    }

    /// <summary>Releases the lattice's owned workspaces after its contour and point borrows end.</summary>
    public void Dispose() {
        if (m_ownsSamples) { m_samples.Dispose(); }
        m_measured.Dispose(); m_thin.Dispose(); m_refined.Dispose(); m_fineKeys.Dispose();
        m_closingBlocks?.Dispose();
        m_roundSlots.Dispose();
        m_crossingData.Dispose(); m_gradientAnswered.Dispose(); m_fineGradients.Dispose();
        m_gradientSamples.Dispose(); m_points.Dispose(); m_surfaceEdges.Dispose(); m_crossingKeys.Dispose(); m_crossedFineCells.Dispose(); m_crossedCoarseCells.Dispose();
        m_gradientBlocks.Dispose();
        m_closedValues.Dispose();
        m_signKnown.Dispose();
        m_cellBlocks.Dispose();
        m_blocks.Dispose();
        m_nearPrefix.Dispose();
        m_nearTables.Dispose();
        m_nearSlots.Dispose();
        m_nearWords.Dispose();
        m_blockGaps.Dispose();
        m_fineValues.Dispose();
        m_blockSlots.Dispose();
        m_signInside.Dispose();
        m_cellMarks.Dispose();
        m_signBlocks.Dispose();
        m_fineMaterials.Dispose();
        m_planEssential.Dispose();
        m_planStrides.Dispose();
        m_planHeld.Dispose();
        m_planThinSplit.Dispose();
        m_planTrial.Dispose();
        m_planChosen.Dispose();
    }

    /// <summary>Gets the fine cells along each axis of a coarse cell: one until <see cref="Refine"/> refines the
    /// lattice.</summary>
    public int Refinement => m_factors.Max;
    /// <summary>Field bound used to certify fine samples and omit gradients in uniform-sign cells.</summary>
    public SdfFieldCertificate Certificate { get; init; }
    /// <summary>Optional render field for confirming an air gap between fine samples of two solids.
    /// The caller keeps this projection alive through surface preparation.</summary>
    public SdfFieldEvaluator? ContactField { get; init; }
    /// <summary>Fine vertices whose values did not require a field query, across both rounds.</summary>
    public long CertifiedSamples { get; private set; }
    /// <summary>Refined cells with no gradient request because every sample certifies the same sign.</summary>
    public long CertifiedGradientCells { get; private set; }
    /// <summary>Gets the coarse cells covered by buried rectangular closing patches.</summary>
    public int ClosingCells { get; private set; }

    /// <summary>Registers a patch of an axis-aligned closing face after the field before the cut
    /// proved solid over its padded box. Every cell must cross only that plane, in the same
    /// direction. An uncertain patch stays at the exterior's resolution.</summary>
    /// <param name="low">First coarse cell of the patch.</param>
    /// <param name="high">Exclusive high cell on each axis.</param>
    /// <param name="axis">Normal axis, along which the patch is one cell deep.</param>
    /// <param name="positive">Whether the outward normal points along the positive axis.</param>
    /// <returns>Whether the patch was registered.</returns>
    public bool TryCloseFace((int X, int Y, int Z) low, (int X, int Y, int Z) high, int axis, bool positive) {
        if (m_planned || (m_factors != SdfLatticeAxes.One) || m_crossingsPrepared) {
            throw new InvalidOperationException(message: "A closing face must be certified before refinement.");
        }
        var size = new SdfLatticeAxes(X: (high.X - low.X), Y: (high.Y - low.Y), Z: (high.Z - low.Z));

        if ((((uint)axis) >= 3) || (size[axis] != 1) || (low.X < 0) || (low.Y < 0) || (low.Z < 0) ||
            (high.X >= m_samplesX) || (high.Y >= m_samplesY) || (high.Z >= m_samplesZ) ||
            (size.X <= 0) || (size.Y <= 0) || (size.Z <= 0)) { return false; }
        for (var z = low.Z; (z <= high.Z); z++) {
            for (var y = low.Y; (y <= high.Y); y++) {
                for (var x = low.X; (x <= high.X); x++) {
                    var first = axis switch { 0 => (x == low.X), 1 => (y == low.Y), _ => (z == low.Z) };
                    var value = ValueAt(x: x, y: y, z: z);

                    if (!float.IsFinite(f: value) || ((value < 0f) != (first == positive))) { return false; }
                    if ((x == high.X) || (y == high.Y) || (z == high.Z)) { continue; }
                    var cell = CellIndex(x: x, y: y, z: z);

                    if ((cell < 0) || (m_closingBlocks?.TryGetValue(key: cell, value: out _) ?? false)) { return false; }
                }
            }
        }
        m_closingBlocks ??= new(m_allocator, m_observer);
        for (var z = low.Z; (z < high.Z); z++) {
            for (var y = low.Y; (y < high.Y); y++) {
                for (var x = low.X; (x < high.X); x++) {
                    m_closingBlocks.Add(key: CellIndex(x: x, y: y, z: z), value: (low.X, low.Y, low.Z, size));
                }
            }
        }
        ClosingCells += size.Product;
        return true;
    }

    /// <summary>Gets the coarse cells <see cref="Refine"/> measured at the fine spacing.</summary>
    public int MeasuredCells { get; private set; }
    /// <summary>Gets the coarse cells contoured at the fine spacing: the measured cells and every cell touching one.</summary>
    public int RefinedCells { get; private set; }
    /// <summary>Gets the fine samples <see cref="RefinePlanned"/> and <see cref="RefineNear"/> named, by why the measured
    /// cell that first named each was measured: a sheet or gap thinner than a cell crosses it, two separate patches cross
    /// it, a region asks its detail there, or a gap region (<see cref="SdfLatticeRegion.Gap"/>) holds it; zeros until a
    /// round has run.</summary>
    public (long Thin, long Patches, long Region, long Gap) FineCauses { get; private set; }
    /// <summary>Gets the sub-cells of the cells measured in two rounds (<see cref="RefineNear"/>) that the second round
    /// measured, those it left to interpolate their corners, and those of the latter whose closed box, once every round was
    /// answered, held measured values of both signs or one too near zero to tell (<see cref="SurfaceRows"/> counts them):
    /// a sub-cell the surface entered that the test passed over. Zeros until each has run.</summary>
    public (long Measured, long Interpolated, long Missed) NearCells { get; private set; }
    /// <summary>Gets whether some cell waits for its second round of fine samples (<see cref="RefineNear"/>), which
    /// <see cref="SurfaceRows"/> and <see cref="Contour"/> refuse to run before.</summary>
    public bool NearPending => m_nearPending;
    /// <summary>Gets the most fine samples the lattice holds once every round is named: those named so far, or while a
    /// second round is still to choose, the plan's bound of both rounds together (<see cref="Plan"/>).</summary>
    public long MostFineSamples => (m_surfaceRowsReleased ? m_fineValues.Length :
        (m_nearPending ? Math.Max(val1: m_planFine, val2: m_fineKeys.Length) : m_fineKeys.Length));
    /// <summary>Gets the lattice's distinct sign-changing edges once its crossings are prepared (<see cref="SurfaceRows"/>),
    /// each of which the contour turns into one quad; zero before.</summary>
    public int CrossingEdgeCount => m_crossingKeys.Length;
    /// <summary>Fine cells tested for crossings in transition rings, excluding spans proven clear.</summary>
    public long RingCellsVisited { get; private set; }
    /// <summary>Gets the workspace bytes <see cref="Contour"/> holds at once beyond what the lattice already holds,
    /// estimated from its crossings (<see cref="CrossingEdgeCount"/>) once they are prepared: a quad a crossing and about a
    /// vertex a crossing, placement buffers sized by the actual patch count, the fine cells' map, the crossing index,
    /// the quads, their corners and axes as extracted, merged and freed of specks, the surface's float planes, and the
    /// diagonal choice's edge set (<see cref="ContourBytesPerCrossing"/>).</summary>
    public long ContourWorkspaceBytes {
        get {
            var full = checked((CrossingEdgeCount * ContourBytesPerCrossing));

            if (m_closingBlocks is not null) { return full; }
            if (!m_mayMerge) {
                // Direct placement needs no incident planes, merged vertex tables or second
                // set of faces. Each crossing supports at most four patches and each patch
                // consumes at least three incident crossings. Include placement, handoffs,
                // the fixed cell index, both copies of connectivity and the edge index.
                const long Direct = (((((4 * (((112 + 64) + 36) + 32)) + 2) / 3) + (2 * 25)) + (3 * 8));

                return Math.Min(val1: full, val2: checked((4096L + (CrossingEdgeCount * Direct))));
            }
            // Every ordinary refined piece fits in one coarse cell. Share its planes,
            // removing the second full set of four incident copies per crossing. Allow
            // for all workers' largest pieces, even when a helper never joins the run.
            // Closing blocks can span several coarse cells and keep the full estimate.
            const long Shared = (ContourBytesPerCrossing - ((4 * 6) * sizeof(double)));

            return Math.Min(val1: full, val2: checked(((CrossingEdgeCount * Shared) + SdfDualContouring.PieceScratchBytes(block: m_factors))));
        }
    }

    /// <summary>The full workspace estimate per crossing, including the crossing index's two
    /// integers. Refined groups can reserve less once the expense of the piece scratch fits
    /// within the plane storage saved (<see cref="ContourWorkspaceBytes"/>).</summary>
    public const long ContourBytesPerCrossing = (960 + (2 * sizeof(int)));

    /// <summary>Gets the spacing the contour's finest cells have along each axis, in world units.</summary>
    public Vector3 ContourCell => (m_cell / new Vector3(x: m_factors.X, y: m_factors.Y, z: m_factors.Z));

    /// <summary>Returns the narrowest spacing, in world units, of the contour cell that holds <paramref name="point"/>:
    /// the coarse spacing where the cell was not measured fine, or the measured cell's stride times <see cref="ContourCell"/>.</summary>
    public float CellAt(Vector3 point) {
        var coarseMin = VectorFunctions.MinComponent(value: m_cell);

        if (m_factors == SdfLatticeAxes.One) { return coarseMin; }

        var cx = Math.Clamp(value: ((int)MathF.Floor(x: ((point.X - m_origin.X) / m_cell.X))), min: 0, max: (m_samplesX - 2));
        var cy = Math.Clamp(value: ((int)MathF.Floor(x: ((point.Y - m_origin.Y) / m_cell.Y))), min: 0, max: (m_samplesY - 2));
        var cz = Math.Clamp(value: ((int)MathF.Floor(x: ((point.Z - m_origin.Z) / m_cell.Z))), min: 0, max: (m_samplesZ - 2));
        var index = CellIndex(x: cx, y: cy, z: cz);

        if ((index < 0) || !m_measured[index]) { return coarseMin; }

        var stride = StrideOf(cell: index);

        return VectorFunctions.MinComponent(value: (ContourCell * new Vector3(x: stride.X, y: stride.Y, z: stride.Z)));
    }
    /// <summary>Copies which coarse cells <see cref="Refine"/> flagged, the cells that contour fine around them and the cells
    /// a thin sheet crosses, for a diagnostic to read after the lattice is gone.</summary>
    /// <returns>The map; of a lattice <see cref="Refine"/> left whole, a map that names every cell unrefined.</returns>
    public SdfRefinementMap RefinementMap() => new(
        asked: m_asked,
        cell: m_cell,
        cellsX: (m_samplesX - 1),
        cellsY: (m_samplesY - 1),
        cellsZ: (m_samplesZ - 1),
        factor: Refinement,
        measured: ((m_factors != SdfLatticeAxes.One) ? WholeCells(cells: m_measured, flagged: static flag => flag) : []),
        origin: m_origin,
        refined: ((m_factors != SdfLatticeAxes.One) ? WholeCells(cells: m_refined, flagged: static flag => flag) : []),
        thin: ((m_factors != SdfLatticeAxes.One) ? WholeCells(cells: m_thin, flagged: static axes => (axes != 0)) : [])
    ) {
        ClosingCells = ClosingCells,
        GapPlans = m_gapPlans,
        GapRequests = m_gapRequests,
    };
    /// <summary>
    /// Chooses the cells the samples cannot resolve and returns the fine samples that resolve them, <paramref name="factor"/>
    /// to a cell along each axis: a cell next to a lattice edge a sheet or gap thinner than a cell crosses (a run of one
    /// sample between two of the other sign whose crossings lie less than a cell apart, or two samples of one sign whose
    /// values fall steeply toward each other from both sides and meet below the surface, where no line beside it crosses
    /// the solid or gap two samples thick, as beside a solid's edge or corner the line crosses near its tip or grazes,
    /// which the contour keeps sharp at the lattice's spacing), a crossed cell whose corner signs hold more than one
    /// surface patch, and
    /// every cell the surface can enter (a corner within half the cell's diagonal of it, so reading within the field's
    /// local modulus at that distance, <paramref name="admission"/>) that overlaps one of
    /// <paramref name="regions"/> and whose samples show the surface turning. The second-difference test of
    /// <see cref="RefineNear"/> also runs on the coarse corners of ordinary region cells away from thin features.
    /// Cells split no finer than their turn needs to contour smooth (<see cref="RoundCell"/>) or their regions ask; in a
    /// region whose field is a bound (<see cref="SdfLatticeRegion.Bound"/>), every such cell, split as the region asks.
    /// <para>The essential cells split <paramref name="factor"/> times. A detected thin sheet or gap splits
    /// <paramref name="thinFactor"/> times, and so does every measured cell sharing a face or an edge with one: a sheet
    /// runs on past the last line that caught it, and a cell of a coarser stride beside it steps over the sheet between
    /// the fine samples the two cells share, ending the sheet in a false cap inside the solid. A region cell splits the
    /// fewest times the finest split divides into by a power of two that reach what it needs, so each split divides the
    /// finest. A cell of a coarser split measures the fine samples on its stride's grid and interpolates the rest inside
    /// each stride cell, and its contour merges each stride cell's fine vertices per connected piece, so its triangles
    /// follow its own split.</para>
    /// <para>A cell only a region asks to refine, a gap region's included, at an even split of four or more, measures in
    /// two rounds: this one names the corners of its sub-cells, each two of its own fine cells a side, and
    /// <see cref="RefineNear"/> names the rest of the sub-cells the surface can enter once these are answered.</para>
    /// </summary>
    /// <param name="factor">The fine cells along each axis of a coarse cell, at least two; fewer when that many would
    /// measure more fine samples than the refinement's budget (<see cref="Refinement"/> reports the split taken).</param>
    /// <param name="regions">The boxes, in the lattice's frame, whose turning surface is contoured finer wherever the
    /// samples put it, each at its own factor (<see cref="SdfLatticeRegion.Factor"/>): the parts of a union whose own
    /// detail is finer than the lattice. Empty for none. Where every region's cells would measure more fine samples than
    /// the refinement's budget, all regions first share the finest split that fits. Remaining room buys finer
    /// splits for gaps first, then for smaller regions. If even two per side does not fit all regions, the same
    /// priority decides which stay coarse.</param>
    /// <param name="thinFactor">An optional finer split for detected sheets and gaps, a power-of-two multiple of
    /// <paramref name="factor"/>.</param>
    /// <param name="admission">The field's local modulus over each cell (<see cref="SdfLatticeAdmission"/>), which a
    /// region cell's nearest corner must read within for the surface to enter it, in place of half the cell's diagonal,
    /// the reach of a unit-Lipschitz field; <see langword="null"/> for that reach everywhere. A bound region
    /// (<see cref="SdfLatticeRegion.Bound"/>) always reads the diagonal.</param>
    /// <returns>The first round of fine samples to measure, in the lattice's frame, with weight one, in the order
    /// <see cref="AnswerRefinement"/> takes their answers; empty when no cell needs refining or even two fine cells a
    /// side would measure too many, and the lattice then contours at its own spacing. The memory is the lattice's, valid
    /// until the next round of points is asked for or the lattice is disposed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="factor"/> is less than two.</exception>
    /// <exception cref="InvalidOperationException">The lattice is already refined or planned.</exception>
    public ReadOnlyMemory<Vector4> Refine(int factor, ReadOnlySpan<SdfLatticeRegion> regions = default, int? thinFactor = null, SdfLatticeAdmission? admission = null) {
        _ = Plan(admission: admission, factor: factor, referenceAxis: VectorFunctions.ComponentAxis(value: m_cell, component: (regions.IsEmpty ? VectorFunctions.MinComponent(value: m_cell) : VectorFunctions.MaxComponent(value: m_cell))), regions: regions, thinFactor: thinFactor);
        return RefinePlanned();
    }
    /// <summary>Chooses the cells and the split <see cref="Refine"/> would, and returns how many fine samples the choice
    /// measures at most, before any storage for them is allocated, so a caller can reserve them exactly first. The choice
    /// stays with the lattice, holding its per-cell masks (<see cref="PlanBytes"/>), until <see cref="RefinePlanned"/>
    /// carries it out or the lattice is disposed.</summary>
    /// <param name="factor">The requested splits along <paramref name="referenceAxis"/>, at least two.</param>
    /// <param name="regions">The boxes whose turning surface is contoured finer, as <see cref="Refine"/> takes them.</param>
    /// <param name="thinFactor">An optional finer split for detected sheets and gaps, as <see cref="Refine"/> takes
    /// it.</param>
    /// <returns>An upper bound of the fine samples <see cref="RefinePlanned"/> and <see cref="RefineNear"/> measure
    /// together, every cell's whole split counted (a sample two cells of different splits share is counted for each), at
    /// most <see cref="MaxFineSamples"/>; zero when nothing refines.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="factor"/> is less than two.</exception>
    /// <exception cref="InvalidOperationException">The lattice is already refined or planned.</exception>
    /// <param name="referenceAxis">The axis whose coarse spacing gave the ordinary split, from X (0) through Z (2).</param>
    /// <param name="admission">The field's local modulus over each cell, as <see cref="Refine"/> takes it.</param>
    public long Plan(int factor, int referenceAxis, ReadOnlySpan<SdfLatticeRegion> regions = default, int? thinFactor = null, SdfLatticeAdmission? admission = null) {
        foreach (var _ in PlanSteps(factor: factor, referenceAxis: referenceAxis, regions: regions.ToArray(), thinFactor: thinFactor, admission: admission)) { }
        return m_planFine;
    }
    /// <summary>Begins the same ordered refinement planner as Plan.</summary>
    public SdfLatticeSteps BeginPlan(int factor, int referenceAxis, ReadOnlyMemory<SdfLatticeRegion> regions,
        int? thinFactor, SdfLatticeAdmission? admission) => new(PlanSteps(admission: admission, factor: factor, referenceAxis: referenceAxis, regions: regions, thinFactor: thinFactor));

    public long PlannedSamples => m_planFine;

    private IEnumerable<bool> PlanSteps(int factor, int referenceAxis, ReadOnlyMemory<SdfLatticeRegion> regions,
        int? thinFactor, SdfLatticeAdmission? admission) {
        var progress = 0;

        ArgumentOutOfRangeException.ThrowIfLessThan(value: factor, other: 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(((uint)referenceAxis), 2u);
        if ((thinFactor is int finer) && (((finer % factor) != 0) || !BitOperations.IsPow2(value: (finer / factor)))) {
            throw new ArgumentOutOfRangeException(paramName: nameof(thinFactor), message: "The thin split must be a power-of-two multiple of the ordinary split.");
        }

        if ((m_factors != SdfLatticeAxes.One) || m_planned) {
            throw new InvalidOperationException(message: "The lattice is already refined or planned.");
        }
        m_planned = true;

        m_asked = factor;
        // The split every cell but a thin one takes at most; `factor` becomes the finest split chosen below.
        var ordinary = factor;

        var cellsX = (m_samplesX - 1);
        var cellsY = (m_samplesY - 1);
        var cellsZ = (m_samplesZ - 1);
        // The per-cell masks are native and span the cells the band keeps (CellIndex): a lattice's cells run to millions,
        // and each mask a split tries is one more. The essential cells, the regions' wanted splits, the thin split's reach
        // and the chosen split's mask are the plan's, kept for RefinePlanned; the rest go at the method's end.
        var cellCount = m_band.CellCapacity;
        var measuredFlags = m_planEssential;

        foreach (var _ in Initialize(measuredFlags, cellCount)) { yield return false; }
        // An alias, since the chosen split's flags take its place.
        var measured = measuredFlags;

        foreach (var _ in Initialize(m_thin, cellCount)) { yield return false; }
        int[] samples = [m_samplesX, m_samplesY, m_samplesZ];
        int[] cells = [cellsX, cellsY, cellsZ];
        float[] spacing = [m_cell.X, m_cell.Y, m_cell.Z];
        var at = new int[3];
        var any = false;
        var hasThin = false;

        // Whether one of the four lattice lines beside sample `at`'s line along `axis` holds two neighbouring samples
        // inside (`inside`), or outside, from `first` to `last` along it: the solid or gap there is a step thick or
        // more. A sheet or gap thinner than a step, crossed along a line within a step, is as thin along the lines beside
        // it, while a solid's edge or corner a line crosses near its tip, or grazes, thickens beside it into the body.
        bool Thickens(Span<int> at, int axis, bool inside, int first, int last) {
            Span<int> p = stackalloc int[3];

            for (var offset = 1; (offset < 3); offset++) {
                var across = ((axis + offset) % 3);

                for (var direction = -1; (direction <= 1); direction += 2) {
                    at.CopyTo(destination: p);
                    p[across] += direction;
                    if ((p[across] < 0) || (p[across] >= samples[across])) {
                        continue;
                    }

                    var run = 0;

                    for (var step = Math.Max(val1: 0, val2: first); (step <= Math.Min(val1: last, val2: (samples[axis] - 1))); step++) {
                        p[axis] = step;
                        run = (((ValueAt(x: p[0], y: p[1], z: p[2]) < 0f) == inside) ? (run + 1) : 0);
                        if (run >= 2) {
                            return true;
                        }
                    }
                }
            }

            return false;
        }
        // A thin solid can hide one flank of a gap. The line sees an exterior sample, a shallow
        // interior sample of the sheet and two samples farther inside the second solid (or the reverse).
        // Extend the second solid's slope toward the sheet. After subtracting both interior depths,
        // only a projected field can confirm an opening smaller than a fine step. This asks for samples and never changes a sign.
        bool GapBeyondSheet(float before, float value, float after, float further) {
            if ((value >= 0f) || (after >= 0f) || ((before < 0f) == (further < 0f))) { return false; }
            var fall = ((before < 0f) ? (value - before) : (after - further));
            var room = ((fall + value) + after);
            var step = (fall / (thinFactor ?? factor));

            if (room > step) { return true; }
            // Below one step, limit the extra work to a sheet less than half a coarse
            // cell thick. Ignore predicted gaps within one sixteenth of a fine step.
            var sheet = ((before < 0f) ? after : value);

            return ((ContactField is not null) && ((MathF.Max(x: before, y: further) + sheet) > (0.5f * fall)) && (room > (step / 16f)));
        }

        // Whether one of the four lattice lines beside sample `at`'s line along `axis` crosses the same sheet or gap
        // (whose samples are inside when `sheetInside`) thinly from `first` to `last` along it: a run of one sheet
        // sample between two of the other sign, or two samples of the other sign the field falls toward from both sides
        // and passes between (PassesBetween). A sheet or gap thinner than a step spans the lines beside the one that
        // caught it; a convex corner a line crosses near its tip is seen by that line alone, the lines beside it either
        // missing the solid or crossing its body, and refining its cells merges their fine vertices into collinear
        // slivers along the crease that the coarse contour's tangent planes keep sharp.
        bool ThinBeside(Span<int> at, int axis, bool sheetInside, int first, int last) {
            Span<int> p = stackalloc int[3];
            var h = spacing[axis];
            var n = samples[axis];

            for (var offset = 1; (offset < 3); offset++) {
                var across = ((axis + offset) % 3);

                if (!ThinAcross(across: across, at: at, p: p)) {
                    return false;
                }
            }

            return true;

            // Whether a line beside this one along `across`, on either side, crosses the sheet thinly: a sheet spans both
            // directions across the line that caught it, where a solid's edge spans one, its own.
            bool ThinAcross(Span<int> at, Span<int> p, int across) {
                for (var direction = -1; (direction <= 1); direction += 2) {
                    at.CopyTo(destination: p);
                    p[across] += direction;
                    if ((p[across] < 0) || (p[across] >= samples[across])) {
                        continue;
                    }

                    float Beside(Span<int> q, int i) {
                        q[axis] = i;

                        return ValueAt(x: q[0], y: q[1], z: q[2]);
                    }

                    for (var i = Math.Max(val1: 1, val2: first); (i <= Math.Min(val1: last, val2: (n - 2))); i++) {
                        var before = Beside(i: (i - 1), q: p);
                        var value = Beside(i: i, q: p);
                        var after = Beside(i: (i + 1), q: p);

                        if (((value < 0f) == sheetInside) && ((before < 0f) != sheetInside) && ((after < 0f) != sheetInside)) {
                            if (RunThickness(after: after, before: before, value: value) < 1f) {
                                return true;
                            }
                        }
                        if (!sheetInside && ((i + 2) < n) && GapBeyondSheet(before: before, value: value, after: after, further: Beside(i: (i + 2), q: p))) { return true; }
                        if (sheetInside && (value >= 0f) && (after >= 0f) && ((i + 2) < n) && BehindRim(before: before, value: value, after: after, further: Beside(i: (i + 2), q: p))) { return true; }
                        if (((i + 2) < n) && ((before < 0f) != sheetInside) && ((value < 0f) != sheetInside) && ((after < 0f) != sheetInside)) {
                            var further = Beside(i: (i + 2), q: p);

                            if ((further < 0f) != sheetInside) {
                                p[axis] = i;

                                var slope = Slope(x: p[0], y: p[1], z: p[2]);

                                p[axis] = (i + 1);
                                slope = MathF.Max(x: slope, y: Slope(x: p[0], y: p[1], z: p[2]));
                                if (MeasureBetween(after: after, before: before, further: further, reach: (h * slope), tolerance: 0.1f, value: value)) {
                                    return true;
                                }
                            }
                        }
                    }
                }

                return false;
            }
        }
        // A wide slab can mask a smaller solid's rounded corner from both axial neighbours.
        // Only a line beside an exposed end can open such a corner. Confirm the opening on
        // the projected field before requesting a finer spacing.
        bool Exposed(Span<int> at, int axis) {
            Span<int> p = stackalloc int[3];

            at.CopyTo(destination: p);
            p[axis]++;
            if (m_band.SkippedAt(x: p[0], y: p[1], z: p[2])) { return false; }
            for (var offset = 1; (offset < 3); offset++) {
                var across = ((axis + offset) % 3);

                for (var direction = -1; (direction <= 1); direction += 2) {
                    at.CopyTo(destination: p);
                    p[across] += direction;
                    if ((p[across] < 0) || (p[across] >= samples[across])) { continue; }
                    var a = ValueAt(x: p[0], y: p[1], z: p[2]);

                    p[axis]++;
                    var b = ValueAt(x: p[0], y: p[1], z: p[2]);

                    if ((a < 0f) != (b < 0f)) { return true; }
                }
            }
            return false;
        }
        var cornerChecks = 0;
        // Marks the cells around the lattice edge from sample `at` along `axis`.
        void MarkEdge(Span<int> at, int axis, bool contact = false) {
            var u = ((axis + 1) % 3);
            var v = ((axis + 2) % 3);
            Span<int> cell = stackalloc int[3];

            cell[axis] = at[axis];
            for (var du = -1; (du <= 0); du++) {
                for (var dv = -1; (dv <= 0); dv++) {
                    cell[u] = (at[u] + du);
                    cell[v] = (at[v] + dv);
                    if ((cell[u] < 0) || (cell[u] >= cells[u]) || (cell[v] < 0) || (cell[v] >= cells[v]) || (cell[axis] >= cells[axis])) {
                        continue;
                    }
                    // A measured cell must start in an unskipped block. This leaves the band's
                    // full halo for its shared samples, split requests and transition ring.
                    if (m_band.SkippedAt(x: cell[0], y: cell[1], z: cell[2])) { continue; }
                    var index = CellIndex(x: cell[0], y: cell[1], z: cell[2]);

                    measured[index] = true;
                    m_thin[index] |= ((byte)(1 << axis));
                    if (contact) { m_thin[index] |= ((byte)(1 << (axis + ContactShift))); }
                    any = true;
                    hasThin = true;
                }
            }
        }

        var held = m_planHeld;

        foreach (var _ in Initialize(held, cellCount)) { yield return false; }

        // Crossed cells holding more than one surface patch. A cell whose outside corners disagree on the material is not
        // refined for that: the material cut (SdfMeshMaterialCut) searches each boundary on the mesh's own edges, and fine
        // cells along a concave seam between two materials merge into collinear vertices whose quads fold. Two patches need
        // a corner of each sign, which a cell whose lowest corner lies in a skipped block never holds (SdfLatticeBand).
        var coarseSigns = new CoarseSigns(cellsX: cellsX, cellsY: cellsY, cellsZ: cellsZ, reads: m_reads);

        foreach (var (cell, x, y, z) in m_band.Cells()) {
            if ((++progress & 63) == 0) { yield return false; }
            if (!m_band.SkippedAt(x: x, y: y, z: z) && (SdfDualContouring.PatchesAt(grid: coarseSigns, x: x, y: y, z: z) > 1)) {
                // A transition ring interpolates between the coarse corners. A face
                // crossing two patches cannot rely on that interpolation. Measure the
                // adjacent cells sharing a face or edge so each crossing can keep both
                // sides through their common boundary.
                foreach (var (i, j, k) in CellsAround(cell: cell)) {
                    if (((i != x) && (j != y) && (k != z)) || m_band.SkippedAt(x: i, y: j, z: k)) { continue; }
                    var neighbour = CellIndex(x: i, y: j, z: k);

                    measured[neighbour] = true;
                    held[neighbour] |= HeldByPatches;
                }
                any = true;
            }
        }

        // Thin sheets and gaps along each axis. A skipped block may store samples where a
        // neighbouring bounds block overlaps it. Two different fills can mimic a steep fall
        // towards a sheet, but the bounds already excluded every edge touching that block.
        var line = new float[Math.Max(val1: m_samplesX, val2: Math.Max(val1: m_samplesY, val2: m_samplesZ))];

        for (var axis = 0; (axis < 3); axis++) {
            var u = ((axis + 1) % 3);
            var v = ((axis + 2) % 3);
            var h = spacing[axis];
            var n = samples[axis];

            for (var k = 0; (k < samples[v]); k++) {
                for (var j = 0; (j < samples[u]); j++) {
                    if ((++progress & 7) == 0) { yield return false; }
                    at[u] = j;
                    at[v] = k;
                    if (!m_samples.TryReadLine(axis: axis, values: line, x: at[0], y: at[1], z: at[2])) { continue; }

                    for (var i = 1; ((i + 1) < n); i++) {
                        at[axis] = i;
                        if (m_band.SkippedAt(x: at[0], y: at[1], z: at[2])) {
                            i |= (SdfLatticeBand.Edge - 1);
                            continue;
                        }

                        var before = line[(i - 1)];
                        var value = line[i];
                        var after = line[(i + 1)];
                        var inside = (value < 0f);

                        // A run of one sample between two of the other sign: a sheet or gap the lattice caught once. A
                        // solid's edge or corner the line crosses near its tip (an acute rim's, a tilted cut's) is as thin
                        // along the line, but thickens beside it (Thickens) or is seen by this line alone (ThinBeside),
                        // and the contour's tangent planes keep it sharp at the lattice's own spacing.
                        if (((before < 0f) != inside) && ((after < 0f) != inside)) {
                            var thickness = RunThickness(after: after, before: before, value: value);

                            at[axis] = i;

                            if ((thickness < 1f) && !Thickens(at: at, axis: axis, first: (i - 1), inside: inside, last: (i + 1)) && ThinBeside(at: at, axis: axis, first: (i - 1), last: (i + 1), sheetInside: inside)) {
                                at[axis] = (i - 1);
                                MarkEdge(at: at, axis: axis);
                                at[axis] = i;
                                MarkEdge(at: at, axis: axis);
                            }
                        }
                        if ((i + 2) >= n) {
                            continue;
                        }

                        // Two samples of one sign, the field falling steeply toward them from both sides: a sheet or gap
                        // that passed between them when the falls meet below the surface.
                        var further = line[(i + 2)];

                        if (((before < 0f) != inside) || ((after < 0f) != inside) || ((further < 0f) != inside)) {
                            // A second solid can occupy the far flank of a thin rim or mask a gap.
                            // Keep a single steep approach only where the lines in both transverse
                            // directions also show that kind of feature.
                            var gap = GapBeyondSheet(after: after, before: before, further: further, value: value);

                            if (gap || BehindRim(after: after, before: before, further: further, value: value)) {
                                at[axis] = (i + 1);
                                if (m_band.SkippedAt(x: at[0], y: at[1], z: at[2])) { continue; }
                                var steep = Slope(x: at[0], y: at[1], z: at[2]);

                                at[axis] = i;
                                steep = MathF.Max(x: steep, y: Slope(x: at[0], y: at[1], z: at[2]));
                                var fall = (gap ? ((before < 0f) ? (value - before) : (after - further)) :
                                    (MathF.Max(x: before, y: further) - MathF.Min(x: value, y: after)));

                                if ((fall > ((0.5f * h) * steep)) && ThinBeside(at: at, axis: axis, first: (i - 1), last: (i + 2), sheetInside: !gap)) { MarkEdge(at: at, axis: axis, contact: gap); }
                            }
                            continue;
                        }
                        if (inside && (ContactField is { } field) &&
                            (!Certificate.Enabled || ((-(value + after) * Certificate.StepScale) <= (h + (2f * Certificate.Padding)))) &&
                            Exposed(at: at, axis: axis)) {
                            if ((++cornerChecks & 15) == 0) { yield return false; }
                            var point = (m_origin + (m_cell * new Vector3(x: at[0], y: at[1], z: at[2])));

                            point[axis] += (0.5f * h);
                            var sample = FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: point));

                            if (field.TryDistance(position: sample, distance: out var clearance, material: out _) && (clearance.Value > 1)) {
                                MarkEdge(at, axis, contact: true);
                                continue;
                            }
                        }
                        // Both falls must be positive. Skip the more expensive slope read when either is absent.
                        if (!(((MathF.Abs(x: before) - MathF.Abs(x: value)) > 0f) && ((MathF.Abs(x: further) - MathF.Abs(x: after)) > 0f))) {
                            continue;
                        }

                        at[axis] = i;

                        var slope = Slope(x: at[0], y: at[1], z: at[2]);

                        at[axis] = (i + 1);
                        if (m_band.SkippedAt(x: at[0], y: at[1], z: at[2])) { continue; }
                        slope = MathF.Max(x: slope, y: Slope(x: at[0], y: at[1], z: at[2]));
                        at[axis] = i;

                        // A solid's edge or corner the line grazes falls toward the pair from both sides as a sheet does,
                        // but the lines beside the pair cross its body a step thick or more (Thickens) or miss it
                        // (ThinBeside). Between two inside samples the falls must meet below the surface by half a fine
                        // cell, a gap the fine samples can open: where two solids touch (a stair's treads, a board on its
                        // table) the falls meet at the surface, and a fillet's notch at the seam's mouth only just below
                        // it. Neither is a gap the fine lattice draws, and measuring its cells leaves the ring around
                        // them, contoured from interpolated corners, to cut the crease above the seam.
                        var tolerance = (inside ? (-0.5f / factor) : 0.1f);

                        // Three pure tests, the cheapest first.
                        if (!MeasureBetween(after: after, before: before, further: further, reach: (h * slope), tolerance: tolerance, value: value)) { continue; }
                        if (Thickens(at: at, axis: axis, first: (i - 1), inside: !inside, last: (i + 2))
                            ? JoinsSheet(after: after, at: at, axis: axis, before: before, further: further, value: value)
                            : ThinBeside(at: at, axis: axis, first: (i - 1), last: (i + 2), sheetInside: !inside)) {
                            MarkEdge(at: at, axis: axis);
                            continue;
                        }
                        // A taper can end between the samples even where a thick
                        // neighbour hides it. Check where the inward slopes meet.
                        // When one flank flattens against another surface, use the
                        // steeper approach on both sides, as in MeasureBetween.
                        if (!inside && (ContactField is { } witness)) {
                            if ((++cornerChecks & 15) == 0) { yield return false; }
                            var left = (before - value);
                            var right = (further - after);
                            var steep = MathF.Max(x: left, y: right);
                            var t = (((value + after) < steep)
                                ? (0.5f + ((0.5f * (value - after)) / steep))
                                : Math.Clamp(max: 1f, min: 0f, value: (((value - after) + right) / (left + right))));
                            var point = (m_origin + (m_cell * new Vector3(x: at[0], y: at[1], z: at[2])));

                            point[axis] += (t * h);
                            var sample = FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: point));

                            if (witness.TryDistance(position: sample, distance: out var probe, material: out _) && (probe.Value < 0)) {
                                MarkEdge(at, axis);
                            }
                        }
                    }
                }
            }
        }

        // Each region's cells the surface can enter: a corner lies within half the cell's diagonal of it, so it reads no
        // more than the field's modulus at that distance over the cell (SdfLatticeAdmission), or the distance itself for a
        // field no admission describes.
        var regionCells = new List<int>[regions.Length];
        var gapFactor = factor;
        // Each region cell's requests by reference axis. A member region's curvature chooses its split once, before
        // the plan maps its spacing to the three axes. Gaps and bound regions supply their split directly.
        using var wanted = new OwnedBuffer<SdfLatticeAxes>(allocator: m_allocator, observer: m_observer);

        foreach (var _ in Initialize(wanted, cellCount)) { yield return false; }
        using var curvature = OwnedBuffer<byte>.OfLength(length: (regions.IsEmpty ? 0 : cellCount), clear: true, allocator: m_allocator, observer: m_observer);
        var detailAxis = VectorFunctions.ComponentAxis(value: m_cell, component: VectorFunctions.MaxComponent(value: m_cell));

        var supports = new List<(GapSupport Support, (int X, int Y, int Z) Low, (int X, int Y, int Z) High)>();

        if (!regions.IsEmpty) {
            var reach = (0.5f * m_cell.Length());
            // The modulus at that reach over each block of cells; a bound region's field is no distance past its band, so
            // its cells keep the reach.
            var admitted = admission?.Cells(cell: m_cell, cells: (cellsX, cellsY, cellsZ), origin: m_origin, radius: reach);

            for (var r = 0; (r < regions.Length); r++) {
                var region = regions.Span[r];
                var cellsOf = new List<int>();
                var gap = region.Gap;
                var asked = (gap.HasValue ? Math.Clamp(value: region.Factor, min: 2, max: MaxGapSplit)
                    : ((region.Factor > 0) ? Math.Clamp(value: region.Factor, min: 2, max: factor) : factor));
                var axes = ((gap is { Normal: var normal })
                    ? new SdfLatticeAxes(X: ((normal.X != 0f) ? asked : 0), Y: ((normal.Y != 0f) ? asked : 0), Z: ((normal.Z != 0f) ? asked : 0))
                    : default);
                var support = ((gap is { } oriented) ? GapSupport.Of(gap: oriented) : default);
                var gapReach = (gap.HasValue ? support.Reach(half: (0.5f * m_cell)) : default);
                var from = ((region.Low - m_origin) / m_cell);
                var to = ((region.High - m_origin) / m_cell);

                var (x0, x1) = (Math.Max(val1: 0, val2: (((int)MathF.Floor(x: from.X)) - 1)), Math.Min(val1: (cellsX - 1), val2: (((int)MathF.Floor(x: to.X)) + 1)));
                var (y0, y1) = (Math.Max(val1: 0, val2: (((int)MathF.Floor(x: from.Y)) - 1)), Math.Min(val1: (cellsY - 1), val2: (((int)MathF.Floor(x: to.Y)) + 1)));
                var (z0, z1) = (Math.Max(val1: 0, val2: (((int)MathF.Floor(x: from.Z)) - 1)), Math.Min(val1: (cellsZ - 1), val2: (((int)MathF.Floor(x: to.Z)) + 1)));

                for (var z = z0; (z <= z1); z++) {
                    for (var y = y0; (y <= y1); y++) {
                        for (var x = x0; (x <= x1); x++) {
                            if ((++progress & 127) == 0) { yield return false; }
                            // Every corner of a cell whose lowest corner lies in a skipped block reads at least the band
                            // from zero, past the reach: the whole run of such cells along X is passed by. (Each test
                            // here only passes a cell by, so their order chooses nothing.)
                            if (m_band.SkippedAt(x: x, y: y, z: z)) {
                                x |= SdfLatticeBand.Mask;
                                continue;
                            }

                            var low = (m_origin + (new Vector3(x: x, y: y, z: z) * m_cell));
                            var high = (low + m_cell);

                            if (!((low.X <= region.High.X) && (high.X >= region.Low.X) &&
                                (low.Y <= region.High.Y) && (high.Y >= region.Low.Y) &&
                                (low.Z <= region.High.Z) && (high.Z >= region.Low.Z))) {
                                continue;
                            }

                            if (gap.HasValue && !support.Meets(center: (low + (0.5f * m_cell)), reach: gapReach)) { continue; }

                            var nearest = float.PositiveInfinity;

                            for (var offset = 0; (offset < 8); offset++) {
                                nearest = MathF.Min(x: nearest, y: MathF.Abs(x: ValueAt(x: (x + (offset & 1)), y: (y + ((offset >> 1) & 1)), z: (z + ((offset >> 2) & 1)))));
                            }
                            if (nearest > ((region.Bound || (admitted is null)) ? reach : admitted.At(x: x, y: y, z: z))) { continue; }

                            var cell = CellIndex(x: x, y: y, z: z);

                            if (m_closingBlocks?.TryGetValue(key: cell, value: out _) == true) { continue; }
                            var split = asked;

                            if (!gap.HasValue && !region.Bound) {
                                // Reuse the stencil where two authored regions meet this cell.
                                ref var bend = ref curvature[cell];

                                if (bend == 0) { bend = ((byte)CurvedSplit(cell: cell, hasThin: hasThin, nearest: nearest, x: x, y: y, z: z)); }
                                split = Math.Min(val1: asked, val2: bend);
                                if (split < 2) { continue; }
                            }
                            wanted[cell] = SdfLatticeAxes.MaxOf(left: wanted[cell], right: (gap.HasValue ? axes : Along(axis: detailAxis, split: split)));
                            cellsOf.Add(item: cell);
                            held[cell] |= ((byte)((gap.HasValue ? HeldByGap : 0) | (region.Bound ? HeldByBound : 0)));
                        }
                    }
                }
                regionCells[r] = cellsOf;
                if (gap.HasValue && (cellsOf.Count > 0)) {
                    m_gapRequests++;
                    gapFactor = Math.Max(val1: gapFactor, val2: asked);
                    supports.Add(item: (support, (x0, y0, z0), (x1, y1, z1)));
                }
                any |= (cellsOf.Count > 0);
            }
        }
        m_gapSupports = [.. supports];

        if (!any) {
            FreePlan();
            m_planFine = 0L;
            yield break;
        }

        // Reserve essential cells, then find the finest common split that serves every region. If even two a
        // side cannot cover the whole request, keep the largest served set with the most resolved gaps.
        var essential = measured;
        var order = new List<int>();
        var gaps = new bool[regions.Length];

        for (var r = 0; (r < regionCells.Length); r++) {
            if (regionCells[r] is { Count: > 0 }) { order.Add(item: r); }
            gaps[r] = regions.Span[r].Gap.HasValue;
        }
        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: order).Sort(comparer: new RegionOrder(Cells: regionCells, Gaps: gaps));

        // The mask each split tries and the best one so far: two native masks that trade places when a split serves more
        // regions, so no split's mask is a copy of its own.
        m_planTrial.Resize(clear: false, length: cellCount, preserve: false);
        m_planChosen.Resize(clear: false, length: cellCount, preserve: false);
        // Aliases the search swaps; the one left chosen is kept for RefinePlanned and the other freed.
        var (trial, chosen) = (m_planTrial, m_planChosen);
        var hasChosen = false;
        var chosenSplit = 0;
        var chosenServed = -1;
        var chosenGaps = -1;
        var chosenCounted = 0L;
        var chosenFactors = SdfLatticeAxes.One;
        // The cells whose fine samples the count holds, the samples each added that no cell counted before it held, and
        // their sum: the distinct fine samples of the counted cells.
        using var countedCells = OwnedBuffer<bool>.OfLength(allocator: m_allocator, clear: false, length: cellCount, observer: m_observer);
        var strides = m_planStrides;

        strides.Resize(clear: false, length: cellCount, preserve: false);
        using var cellSamples = OwnedBuffer<int>.OfLength(allocator: m_allocator, clear: false, length: cellCount, observer: m_observer);
        var included = countedCells;
        var counted = 0L;
        using var selected = new OwnedBuffer<int>(allocator: m_allocator, observer: m_observer);
        var factors = SdfLatticeAxes.One;
        var trialFactor = 1;
        var strideLimit = 1;

        m_hasThin = hasThin;
        var thinFinest = (hasThin ? (thinFactor ?? factor) : factor);
        var finestGap = ((gapFactor > ordinary) ? (int)BitOperations.RoundUpToPowerOf2(value: ((uint)gapFactor)) : ordinary);
        var finest = Math.Max(val1: thinFinest, val2: finestGap);

        m_asked = finest;
        // The cells the thin split reaches: each thin cell and every cell sharing one of its faces or edges. A sheet runs on
        // past the last line that caught it (a nearer solid caps the falls a line reads), and a measured cell of a coarser
        // stride beside a thin cell reads the thin cell's fine samples on the face or edge they share while it interpolates
        // its own from its stride's grid, which steps over the sheet: the sheet ends in a false cap at the shared face,
        // inside the solid, and the stride cell's merged vertex takes the mean of the sheet's two faces.
        var thinSplit = m_planThinSplit;

        foreach (var _ in Initialize(thinSplit, cellCount)) { yield return false; }
        if (thinFinest > ordinary) {
            foreach (var (cell, x, y, z) in m_band.Cells()) {
                if ((++progress & 63) == 0) { yield return false; }
                var axes = m_thin[cell];

                if (axes == 0) { continue; }

                for (var dz = Math.Max(val1: 0, val2: (z - 1)); (dz <= Math.Min(val1: (cellsZ - 1), val2: (z + 1))); dz++) {
                    for (var dy = Math.Max(val1: 0, val2: (y - 1)); (dy <= Math.Min(val1: (cellsY - 1), val2: (y + 1))); dy++) {
                        for (var dx = Math.Max(val1: 0, val2: (x - 1)); (dx <= Math.Min(val1: (cellsX - 1), val2: (x + 1))); dx++) {
                            // A cell meeting this one at a corner alone shares only a coarse sample.
                            if (((((dx != x) ? 1 : 0) + ((dy != y) ? 1 : 0)) + ((dz != z) ? 1 : 0)) < 3) { thinSplit[CellIndex(x: dx, y: dy, z: dz)] |= axes; }
                        }
                    }
                }
            }
        }
        // Try the finer thin cells on a grid which still divides into the original cells. If this costs too much,
        // all candidates below it follow the ordinary budget and split rules.
        var fits = false;

        for (var split = finest; (split >= 2); split--) {
            if ((split > ordinary) && (split > gapFactor) && (split != finestGap) &&
                (((thinFinest % split) != 0) || !BitOperations.IsPow2(value: (thinFinest / split)))) { continue; }
            // Coordinates are ints, but keys describe the sparse grid in a long. Both must fit before assigning
            // slots, including the six crossing keys that can start at any fine sample.
            if (!FitsKeys(split: split)) { continue; }
            for (var atCell = 0; (atCell < cellCount); atCell += 16384) {
                var count = Math.Min(val1: 16384, val2: (cellCount - atCell));

                essential.AsSpan(length: count, start: atCell).CopyTo(destination: trial.AsSpan(length: count, start: atCell));
                yield return false;
            }

            trialFactor = split;
            factors = new SdfLatticeAxes(uniform: (split >> BitOperations.TrailingZeroCount(value: ((uint)split))));
            selected.Clear();
            foreach (var (cell, _, _, _) in m_band.Cells()) {
                if ((++progress & 63) == 0) { yield return false; }
                if (trial[cell]) { Include(cell: cell); }
            }
            foreach (var _ in CountFrom(first: 0)) { yield return false; }
            if (!fits) { continue; }

            var served = 0;
            var resolvedGaps = 0;

            foreach (var r in order) {
                var first = selected.Length;
                var before = factors;

                foreach (var cell in regionCells[r]) {
                    if ((++progress & 127) == 0) { yield return false; }
                    if (!trial[cell]) { Include(cell: cell); }
                }

                var expands = (factors != before);

                foreach (var _ in CountFrom(first: (expands ? 0 : first))) { yield return false; }
                if (fits) {
                    served++;
                    if ((regions.Span[r].Gap is { Normal: var normal }) && GapReaches(cells: regionCells[r], normal: normal, requested: regions.Span[r].Factor)) { resolvedGaps++; }
                    continue;
                }

                for (var read = first; (read < selected.Length); read++) {
                    var cell = selected[read];

                    if ((++progress & 31) == 0) { yield return false; }
                    trial[cell] = false;
                    if (expands || !countedCells[cell]) { continue; }
                    countedCells[cell] = false;
                    counted -= cellSamples[cell];
                }
                selected.Resize(length: first, clear: false);
                if (expands) {
                    factors = before;
                    foreach (var _ in CountFrom(first: 0)) { yield return false; }
                }
            }
            if ((served > chosenServed) || ((served == chosenServed) && ((resolvedGaps > chosenGaps) ||
                ((resolvedGaps == m_gapRequests) && (split >= gapFactor) && (split > ordinary) && (counted < chosenCounted))))) {
                (trial, chosen) = (chosen, trial);
                (hasChosen, chosenSplit, chosenServed, chosenCounted) = (true, split, served, counted);
                chosenGaps = resolvedGaps;
                chosenFactors = factors;
            }
            if ((served == order.Count) && ((split <= gapFactor) || (gapFactor == ordinary))) { break; }
        }

        bool FitsKeys(int split) => ((Math.Max(val1: cellsX, val2: Math.Max(val1: cellsY, val2: cellsZ)) <= ((int.MaxValue - 1) / split)) &&
            (m_count <= ((((long.MaxValue / 6) / split) / split) / split)));

        // A new reason can widen the lattice. Count the prior cells again only when this changes their grid.
        void Include(int cell) {
            trial[cell] = true;
            selected.Add(item: cell);
            var (stride, minimum) = SplitOf(needs: Needs(requests: ReferenceRequests(cell: cell), refinement: trialFactor), refinement: trialFactor);
            strides[cell] = stride;
            factors = SdfLatticeAxes.MaxOf(left: factors, right: minimum);
        }
        IEnumerable<bool> CountFrom(int first) {
            strideLimit = Math.Max(val1: factors.X.LowestSetBit(), val2: Math.Max(val1: factors.Y.LowestSetBit(), val2: factors.Z.LowestSetBit()));
            if (first == 0) {
                foreach (var _ in Initialize(countedCells, cellCount)) { yield return false; }
                counted = 0L;
            }
            for (var read = first; (read < selected.Length); read++) {
                var cell = selected[read];

                if ((++progress & 31) == 0) { yield return false; }
                var fresh = DistinctSamples(cell: cell);

                countedCells[cell] = true;
                cellSamples[cell] = fresh;
                counted += fresh;
                if (counted > MaxFineSamples) { fits = false; yield break; }
            }
            fits = true;
        }
        SdfLatticeAxes CellSplit(int cell) => (factors / CellStrides(factors: factors, stride: strides[cell]));

        bool GapReaches(List<int> cells, Vector3 normal, int requested) {
            foreach (var cell in cells) {
                var split = CellSplit(cell: cell);

                if (((normal.X != 0f) && (split.X < requested)) || ((normal.Y != 0f) && (split.Y < requested)) || ((normal.Z != 0f) && (split.Z < requested))) {
                    return false;
                }
            }
            return true;
        }

        // Count boundary and interior classes separately. A class is charged once across cells with equal grids.
        // Different grids can share samples, so this is a bound on the number of distinct places.
        int DistinctSamples(int cell) {
            var (x, y, z) = m_band.CellOf(index: cell);
            var split = CellSplit(cell: cell);
            var stride = Math.Min(val1: strides[cell], val2: strideLimit);
            var fresh = 0;

            for (var iz = 0; (iz < 3); iz++) {
                for (var iy = 0; (iy < 3); iy++) {
                    for (var ix = 0; (ix < 3); ix++) {
                        var faceX = (ix != 1);
                        var faceY = (iy != 1);
                        var faceZ = (iz != 1);

                        if (faceX && faceY && faceZ) { continue; }
                        if ((faceX || faceY || faceZ) && HeldByCounted(ix: ix, iy: iy, iz: iz, stride: stride, x: x, y: y, z: z)) { continue; }
                        fresh += (((faceX ? 1 : (split.X - 1)) * (faceY ? 1 : (split.Y - 1))) * (faceZ ? 1 : (split.Z - 1)));
                    }
                }
            }
            return fresh;
        }
        SdfLatticeAxes ReferenceRequests(int cell) {
            var axes = m_thin[cell] | thinSplit[cell];
            var thin = new SdfLatticeAxes(X: (((axes & 1) != 0) ? thinFinest : 0), Y: (((axes & 2) != 0) ? thinFinest : 0), Z: (((axes & 4) != 0) ? thinFinest : 0));
            var patches = (((held[cell] & HeldByPatches) != 0) ? Along(axis: referenceAxis, split: ordinary) : default);

            return SdfLatticeAxes.MaxOf(left: wanted[cell], right: SdfLatticeAxes.MaxOf(left: thin, right: patches));
        }
        bool HeldByCounted(int ix, int iy, int iz, int stride, int x, int y, int z) {
            var (lowX, highX) = ((((ix == 0) && (x > 0)) ? -1 : 0), (((ix == 2) && ((x + 1) < cellsX)) ? 1 : 0));
            var (lowY, highY) = ((((iy == 0) && (y > 0)) ? -1 : 0), (((iy == 2) && ((y + 1) < cellsY)) ? 1 : 0));
            var (lowZ, highZ) = ((((iz == 0) && (z > 0)) ? -1 : 0), (((iz == 2) && ((z + 1) < cellsZ)) ? 1 : 0));

            for (var dz = lowZ; (dz <= highZ); dz++) {
                for (var dy = lowY; (dy <= highY); dy++) {
                    for (var dx = lowX; (dx <= highX); dx++) {
                        if ((dx | dy | dz) == 0) { continue; }
                        var cell = CellIndex(x: (x + dx), y: (y + dy), z: (z + dz));

                        if (included[cell] && (Math.Min(val1: strides[cell], val2: strideLimit) == stride)) { return true; }
                    }
                }
            }
            return false;
        }

        if (!hasChosen) {
            FreePlan();
            m_planFine = 0L;
            yield break;
        }
        trial.Free();
        selected.Clear();
        foreach (var (cell, _, _, _) in m_band.Cells()) {
            if ((++progress & 63) == 0) { yield return false; }
            if (chosen[cell]) { selected.Add(item: cell); }
        }

        // Lift the shared grid by powers of two. Scaling its strides by the same factor preserves all
        // admitted samples until a region actually takes a finer split. Its cells switch grids one at a
        // time. Each switch subtracts only the samples no other holder still owns on the old grid, then
        // adds only the samples no other holder already owns on the new one. A failed trial restores
        // its old strides, including upgrades from overlapping regions. No other cell is recounted.
        var common = chosenSplit;
        var grid = common;

        if ((order.Count != 0) && (chosenServed == order.Count)) {
            var most = Math.Max(val1: gapFactor, val2: ordinary);

            while ((grid < most) && (grid <= (int.MaxValue / 2)) && FitsKeys(split: (grid * 2))) { grid *= 2; }
        }
        SdfLatticeAxes Lift(int split) {
            var multiple = (split / common);

            return new(X: (chosenFactors.X * multiple), Y: (chosenFactors.Y * multiple), Z: (chosenFactors.Z * multiple));
        }
        if (grid > common) {
            factors = Lift(split: grid);
            strideLimit = Math.Max(val1: factors.X.LowestSetBit(), val2: Math.Max(val1: factors.Y.LowestSetBit(), val2: factors.Z.LowestSetBit()));
            included = chosen;
            for (var i = 0; (i < selected.Length); i++) {
                if ((++progress & 127) == 0) { yield return false; }
                var cell = selected[i];

                strides[cell] = StrideReaching(factor: grid, split: Needs(requests: ReferenceRequests(cell: cell), refinement: common).Max);
            }
            foreach (var r in order) {
                var wantedSplit = regions.Span[r].Factor;
                var target = (gaps[r] ? Math.Min(val1: MaxGapSplit, val2: wantedSplit) :
                    ((wantedSplit > 0) ? Math.Min(val1: ordinary, val2: wantedSplit) : ordinary));

                if (target <= common) { continue; }
                var split = grid;

                while ((split / 2) >= target) { split /= 2; }
                for (; (split > common); split /= 2) {
                    var total = chosenCounted;
                    var raised = false;

                    foreach (var cell in regionCells[r]) {
                        if ((++progress & 31) == 0) { yield return false; }
                        var previous = cellSamples[cell] = strides[cell];
                        var request = Math.Min(val1: split, val2: ReferenceRequests(cell: cell).Max);
                        var next = StrideReaching(factor: grid, split: request);

                        if (next >= previous) { continue; }
                        total -= DistinctSamples(cell: cell);
                        strides[cell] = next;
                        total += DistinctSamples(cell: cell);
                        raised = true;
                    }
                    if (total <= MaxFineSamples) {
                        chosenCounted = total;
                        if (raised) { chosenSplit = Math.Max(val1: chosenSplit, val2: split); }
                        break;
                    }
                    foreach (var cell in regionCells[r]) {
                        if ((++progress & 127) == 0) { yield return false; }
                        strides[cell] = cellSamples[cell];
                    }
                }
            }
            chosenFactors = Lift(split: chosenSplit);
        }
        m_planMeasured = chosen;
        m_planFactor = chosenSplit;
        m_planFactors = chosenFactors;
        m_planOrdinary = ordinary;
        // Every local grid starts as a subset of its admitted grid. Narrowing a face retains that bound.
        for (var i = 0; (i < selected.Length); i++) {
            if ((++progress & 63) == 0) { yield return false; }
            var cell = selected[i];
            var limit = ((grid > common) ? (grid / strides[cell]) : common);
            var needs = Needs(requests: ReferenceRequests(cell: cell), refinement: limit);
            var stride = StrideReaching(factor: chosenSplit, split: needs.Max);
            var local = new SdfLatticeAxes(X: StrideReaching(factor: chosenFactors.X, split: needs.X), Y: StrideReaching(factor: chosenFactors.Y, split: needs.Y), Z: StrideReaching(factor: chosenFactors.Z, split: needs.Z));

            strides[cell] = PackStride(stride: local) | (BitOperations.Log2(value: ((uint)stride)) << StrideOrderShift);
        }
        foreach (var _ in NarrowFaceGrids(cells: selected, factors: chosenFactors, measured: chosen)) { yield return false; }
        m_planFine = chosenCounted;
        m_gapPlans = 0;
        foreach (var r in order) {
            if (regions.Span[r].Gap is not { Normal: var normal }) { continue; }
            var requested = regions.Span[r].Factor;
            var reached = true;

            foreach (var cell in regionCells[r]) {
                if ((++progress & 127) == 0) { yield return false; }
                if (!chosen[cell]) { reached = false; break; }
                var split = (chosenFactors / UnpackStride(packed: strides[cell]));

                if (((normal.X != 0f) && (split.X < requested)) || ((normal.Y != 0f) && (split.Y < requested)) ||
                    ((normal.Z != 0f) && (split.Z < requested))) { reached = false; break; }
            }
            if (reached) { m_gapPlans++; }
        }
        m_planSignBytes = SignBytes(factors: chosenFactors, fine: chosenCounted, ordinary: ordinary, split: chosenSplit);

        yield break;
    }

    /// <summary>Carries out the choice <see cref="Plan"/> made and returns the fine samples that resolve the cells it
    /// chose, as <see cref="Refine"/> does; the plan's masks are freed once the samples are numbered.</summary>
    /// <returns>The fine samples to measure, as <see cref="Refine"/> returns them; empty when the plan refines nothing or
    /// there is no plan.</returns>
    /// <exception cref="InvalidOperationException">The lattice is already refined.</exception>
    public ReadOnlyMemory<Vector4> RefinePlanned() {
        foreach (var _ in RefinePlannedSteps()) { }
        return RefinedPoints;
    }
    public SdfLatticeSteps BeginRefinePlanned() => new(RefinePlannedSteps());

    public ReadOnlyMemory<Vector4> RefinedPoints { get; private set; }

    // Fine and gradient samples are appended, then addressed by their stable ordinal. Pages never move,
    // so crossing a growth boundary costs one page even for a lattice with millions of prior samples.
    private sealed class SampleKeys<T>(IAllocator? allocator, IAllocationObserver? observer) : IDisposable where T : unmanaged {
        private const int Count = (1 << Shift);
        private const int Shift = 13;

        private readonly List<OwnedBuffer<T>> m_pages = [];

        public long Bytes => ((m_pages.Count == 0) ? 0L :
            ((((long)m_pages[0].Capacity) + (((long)(m_pages.Count - 1)) * Count)) * Unsafe.SizeOf<T>()));
        public int Length { get; private set; }

        public T this[int index] => m_pages[(index >> Shift)][index & (Count - 1)];

        public void Add(T item) {
            var page = (Length >> Shift);

            if (page == m_pages.Count) {
                m_pages.Add(item: new OwnedBuffer<T>(allocator: allocator, capacity: ((page == 0) ? 128 : Count), observer: observer));
            }
            m_pages[page].Add(item: item);
            Length++;
        }
        public void Clear() {
            foreach (var page in m_pages) { page.Clear(); }
            Length = 0;
        }
        // Removing each page before yielding also leaves disposal safe on cancellation.
        public IEnumerable<bool> Release() {
            Length = 0;
            while (m_pages.Count > 0) {
                var last = (m_pages.Count - 1);

                m_pages[last].Dispose();
                m_pages.RemoveAt(index: last);
                if ((last & 31) == 0) { yield return false; }
            }
        }
        public void Dispose() {
            foreach (var page in m_pages) { page.Dispose(); }
            m_pages.Clear();
            Length = 0;
        }
    }

    // Reserving an uninitialized plane is cheap. Touching its pages is proportional to the lattice, so
    // initialize only the fresh suffix in bounded runs. Earlier rounds keep their values and materials.
    private static IEnumerable<bool> Initialize<T>(OwnedBuffer<T> plane, int length, T value = default, bool preserve = false) where T : unmanaged {
        var first = (preserve ? plane.Length : 0);

        plane.Resize(length, clear: false, preserve: preserve);
        var stride = Math.Max(val1: 1, val2: (65536 / Unsafe.SizeOf<T>()));

        while (first < length) {
            var count = Math.Min(val1: (length - first), val2: stride);

            plane.AsSpan(length: count, start: first).Fill(value: value);
            first += count;
            yield return false;
        }
    }
    private IEnumerable<bool> RefinePlannedSteps() {
        RefinedPoints = default;
        var progress = 0;

        if (m_factors != SdfLatticeAxes.One) {
            throw new InvalidOperationException(message: "The lattice is already refined.");
        }
        if (m_planMeasured is not { } measured) { yield break; }

        var factor = m_planFactor;
        var ordinary = m_planOrdinary;
        var essential = m_planEssential;
        var thinSplit = m_planThinSplit;
        var cellsX = (m_samplesX - 1);
        var cellsY = (m_samplesY - 1);
        var cellsZ = (m_samplesZ - 1);
        var cellCount = m_band.CellCapacity;

        // Every cell touching a measured cell contours at the fine spacing too, from its coarse corners, so no cell that
        // contours whole meets a measured fine sample.
        foreach (var _ in Initialize(m_refined, cellCount)) { yield return false; }
        var measuredCount = 0;
        var refinedCount = 0;
        // The fine samples first measured for a thin cell, a cell two patches cross, a region's cell and a gap region's
        // (FineCauses). A thin cell is one a thin sheet or gap crosses (m_thin), whichever split it takes, or one the thin
        // split reaches: where the thin split is the ordinary one, no cell is in its reach and a thin cell is essential too.
        long fineThin = 0, fineEssential = 0, fineRegion = 0, fineGap = 0;

        foreach (var (cell, x, y, z) in m_band.Cells()) {
            if ((++progress & 63) == 0) { yield return false; }
            if (!measured[cell]) {
                continue;
            }
            measuredCount++;
            for (var dz = Math.Max(val1: 0, val2: (z - 1)); (dz <= Math.Min(val1: (cellsZ - 1), val2: (z + 1))); dz++) {
                for (var dy = Math.Max(val1: 0, val2: (y - 1)); (dy <= Math.Min(val1: (cellsY - 1), val2: (y + 1))); dy++) {
                    for (var dx = Math.Max(val1: 0, val2: (x - 1)); (dx <= Math.Min(val1: (cellsX - 1), val2: (x + 1))); dx++) {
                        m_refined[CellIndex(x: dx, y: dy, z: dz)] = true;
                    }
                }
            }
        }
        for (var index = 0; (index < m_refined.Length); index++) {
            if ((index & 4095) == 0) { yield return false; }
            refinedCount += (m_refined[index] ? 1 : 0);
        }

        // Whether a measured cell is measured in two rounds (RefineNear): a cell a region alone asks to refine, a gap
        // region's included, at an even split of four or more, which no bound region holds and no thin cell shares a face or
        // edge with (the run of a thin sheet past the line that caught it is measured whole, as the thin split's reach
        // measures it). Every other measured cell measures its split in one round.
        bool Protected(int cell) => (essential[cell] || (thinSplit[cell] != 0) ||
            ((m_planHeld[cell] & HeldByBound) != 0) || TouchesThin(cell: cell));

        m_factors = m_planFactors;
        Divide(factor: m_factors);
        foreach (var _ in FineKeys(split: m_factors)) { yield return false; }

        // Number the first grid in each block in cell order, x fastest within each grid.
        IEnumerable<bool> FineKeys(SdfLatticeAxes split) {
            var blocks = 0;
            var nearWords = 0;
            var gridSlots = 0;

            foreach (var _ in Initialize(m_cellBlocks, cellCount, -1)) { yield return false; }
            m_blocks.Resize(clear: false, length: measuredCount, preserve: false);
            foreach (var _ in Initialize(m_blockGaps, BitWords.WordsFor(members: measuredCount))) { yield return false; }
            foreach (var (cell, _, _, _) in m_band.Cells()) {
                if ((++progress & 63) == 0) { yield return false; }
                if (!measured[cell]) { continue; }

                var axes = UnpackStride(packed: m_planStrides[cell]);
                var shape = NearShape.Of(factor: split, stride: axes);
                var preserve = Protected(cell: cell);
                var twoRound = (!preserve && (shape.Step != shape.Stride));
                var gridStride = (twoRound ? shape.Step : axes);
                var count = (split / gridStride);

                m_cellBlocks[cell] = blocks;
                m_blocks[blocks] = new SlotBlock(First: gridSlots, Width: (count.X + 1), Height: (count.Y + 1), GridShifts: PackStride(stride: gridStride), StrideShifts: PackStride(stride: axes), NearWord: (twoRound ? nearWords : -1), AllNear: false, Protected: preserve);
                gridSlots += GridPlaces(factor: count);
                if (twoRound) { nearWords += shape.Words; }
                if ((m_planHeld[cell] & HeldByGap) != 0) { BitWords.Add(index: blocks, words: m_blockGaps.GetSpan()); }
                m_nearPending |= twoRound;
                blocks++;
            }
            foreach (var _ in Initialize(m_nearWords, nearWords)) { yield return false; }
            foreach (var _ in Initialize(m_blockSlots, gridSlots, -1)) { yield return false; }
            m_fineKeys.Clear();

            foreach (var (cell, x, y, z) in m_band.Cells()) {
                if ((++progress & 63) == 0) { yield return false; }
                if (m_cellBlocks[cell] is not (var at and >= 0)) { continue; }

                var stride = UnpackStride(packed: m_blocks[at].GridShifts);

                for (var lz = 0; (lz <= split.Z); lz += stride.Z) {
                    for (var ly = 0; (ly <= split.Y); ly += stride.Y) {
                        for (var lx = 0; (lx <= split.X); lx += stride.X) {
                            if ((++progress & 255) == 0) { yield return false; }
                            if (!NumberPlace(block: at, cx: x, cy: y, cz: z, lx: lx, ly: ly, lz: lz)) { continue; }
                            if ((thinSplit[cell] != 0) || (m_thin[cell] != 0)) { fineThin++; } else if (essential[cell]) { fineEssential++; } else if ((m_planHeld[cell] & HeldByGap) != 0) { fineGap++; } else { fineRegion++; }
                        }
                    }
                }
            }
        }

        m_cacheFineSigns = CachesSigns(factors: m_factors, fine: m_planFine, ordinary: ordinary, split: factor);
        m_measured.Resize(cellCount, clear: false, preserve: false);
        for (var first = 0; (first < cellCount); first += 16384) {
            var count = Math.Min(val1: (cellCount - first), val2: 16384);

            measured.AsSpan(length: count, start: first).CopyTo(destination: m_measured.AsSpan(length: count, start: first));
            yield return false;
        }
        // The plan's masks have done their work; they go before the fine samples' storage is made. The gap regions' supports
        // stay for a second round.
        FreePlan(thin: false);
        if (!m_nearPending) { ForgetGaps(); }
        MeasuredCells = measuredCount;
        RefinedCells = refinedCount;
        FineCauses = (fineThin, fineEssential, fineRegion, fineGap);

        System.Diagnostics.Debug.Assert(condition: (m_fineKeys.Length <= m_planFine), message: "The plan's count bounds the fine samples it measures.");

        foreach (var _ in Round(first: 0)) { yield return false; }
    }

    /// <summary>Chooses the second round of the cells <see cref="RefinePlanned"/> measures in two rounds, once its first
    /// round is answered, and returns the round's fine samples. Such a cell is one a region alone asks to refine, a gap
    /// region's included, at an even split of four or more, which no bound region holds and no thin sheet's cell shares a
    /// face or edge with; its first round measured the corners of its sub-cells, each two of the cell's own fine cells a
    /// side. The second round measures each sub-cell the surface can enter at the cell's own split: one whose values
    /// measured in its closed box (its corners, and any finer sample a neighbouring cell measured on its faces) are not all
    /// surely of one sign, or whose smallest value in magnitude is no more than half the sum over the three axes of the
    /// largest second difference of the first round's samples about its corners. That bound is four times the smooth
    /// field's interpolation error, so a sheet thinner than a fine cell whose field kinks between two first-round samples
    /// refines its sub-cell, as the full split's sample between them would catch it. In a cell a gap region holds, every
    /// sub-cell the gap's support (<see cref="SdfLatticeRegion.Gap"/>) meets is measured as well, since the solids either
    /// side of a gap can bend the field back between the first round's samples. Every other sub-cell interpolates its
    /// corners, as a cell of a coarser stride interpolates its stride cells.</summary>
    /// <returns>The second round's fine samples, in the lattice's frame, with weight one, in the order
    /// <see cref="AnswerRefinement"/> takes their answers; empty when no cell waits for a second round or no sub-cell
    /// needs one. The memory is the lattice's, valid until the next round of points is asked for or the lattice is
    /// disposed.</returns>
    public ReadOnlyMemory<Vector4> RefineNear() {
        foreach (var _ in RefineNearSteps()) { }
        return RefinedPoints;
    }
    public SdfLatticeSteps BeginRefineNear() => new(RefineNearSteps());

    private IEnumerable<bool> RefineNearSteps() {
        RefinedPoints = default;
        var progress = 0;

        if (!m_nearPending) { yield break; }
        m_nearPending = false;

        var factor = m_factors;
        var first = m_fineKeys.Length;

        var (measuredNear, interpolatedNear, gapNamed) = (0L, 0L, 0L);
        // The test's workspace, sized for the finest two-round cell: one of stride one has factor / 2 sub-cells a side.
        using var scratch = new NearScratch(allocator: m_allocator, most: NearShape.Of(factor: factor, stride: SdfLatticeAxes.One).Count, observer: m_observer);

        // Every block's sub-cells are chosen from the first round's values alone before any second-round sample is
        // numbered, so no choice reads a slot whose value is still to come; a choice reads a neighbour's block only for its
        // first round's stride (CoarsestStride), which stays until every choice is made.
        foreach (var (cell, _, _, _) in m_band.Cells()) {
            if ((++progress & 63) == 0) { yield return false; }
            if ((m_cellBlocks[cell] is var block and >= 0) && (m_blocks[block].NearWord is var at and >= 0)) {
                var shape = NearShape.Of(factor: factor, stride: StrideOf(cell: cell));

                if ((++progress & 3) == 0) { yield return false; }
                NearSubCells(cell: cell, near: m_nearWords.GetSpan().Slice(length: shape.Words, start: at), scratch: scratch, shape: shape);
            }
        }
        foreach (var _ in GapSubCells()) { yield return false; }
        foreach (var _ in SizeNearSlots()) { yield return false; }

        foreach (var (cell, cx, cy, cz) in m_band.Cells()) {
            if ((++progress & 63) == 0) { yield return false; }
            if ((m_cellBlocks[cell] is not (var block and >= 0)) || (m_blocks[block].NearWord is not (var at and >= 0))) { continue; }

            var shape = NearShape.Of(factor: factor, stride: StrideOf(cell: cell));

            var (chosen, before) = (0, m_fineKeys.Length);

            for (var word = 0; (word < shape.Words); word++) {
                var table = m_nearPrefix[(at + word)];

                for (var walk = m_nearWords[(at + word)]; (walk != 0UL); walk &= (walk - 1UL)) {
                    if ((++progress & 63) == 0) { yield return false; }
                    var bit = ((word << 6) + BitOperations.TrailingZeroCount(value: walk));

                    var (bx, by, bz) = shape.StartOf(bit: bit);
                    var stride = shape.Stride;

                    chosen++;

                    for (var places = m_nearTables[table++].Places; (places != 0); places &= (places - 1)) {
                        var place = BitOperations.TrailingZeroCount(value: places);

                        _ = NumberPlace(cx: cx, cy: cy, cz: cz, lx: (bx + ((place % 3) * stride.X)), ly: (by + (((place / 3) % 3) * stride.Y)),
                            lz: (bz + ((place / 9) * stride.Z)), block: block);
                    }
                }
            }

            var all = shape.SubCells;

            measuredNear += chosen;
            interpolatedNear += (all - chosen);
            if (BitWords.Contains(index: block, words: m_blockGaps.GetSpan())) { gapNamed += (m_fineKeys.Length - before); }
            if (chosen == all) { m_blocks[block] = m_blocks[block] with { AllNear = true }; }
        }

        var named = (m_fineKeys.Length - first);

        ForgetGaps();
        FineCauses = (FineCauses with { Gap = (FineCauses.Gap + gapNamed), Region = (FineCauses.Region + (named - gapNamed)) });
        NearCells = (measuredNear, interpolatedNear, 0L);
        System.Diagnostics.Debug.Assert(condition: (m_fineKeys.Length <= m_planFine), message: "The plan's count bounds the fine samples both rounds measure.");

        if (named > 0) { foreach (var _ in Round(first: first)) { yield return false; } }
    }
    // Prefix ranks address the tables in global mask order. Inside a table, only places owned by that sub-cell
    // need storage. The first measured sub-cell in bit order owns a shared place.
    private IEnumerable<bool> SizeNearSlots() {
        var words = m_nearWords;
        var tables = 0;

        m_nearPrefix.Resize(length: words.Length, clear: false, preserve: false);
        for (var word = 0; (word < words.Length); word++) {
            if ((word & 2047) == 2047) { yield return false; }
            m_nearPrefix[word] = tables;
            tables += BitOperations.PopCount(value: words[word]);
        }
        m_nearTables.Resize(clear: false, length: tables, preserve: false);

        var total = 0;
        var measured = 0;

        for (var at = 0; (at < m_blocks.Length); at++) {
            if ((at & 31) == 0) { yield return false; }
            var block = m_blocks[at];

            if (block.NearWord < 0) { continue; }
            var shape = NearShape.Of(factor: m_factors, stride: block.Stride);

            for (var word = 0; (word < shape.Words); word++) {
                var table = m_nearPrefix[(block.NearWord + word)];

                for (var walk = m_nearWords[(block.NearWord + word)]; (walk != 0UL); walk &= (walk - 1UL)) {
                    var bit = ((word << 6) + BitOperations.TrailingZeroCount(value: walk));

                    if ((++measured & 127) == 0) { yield return false; }
                    var places = shape.OffGridPlaces(bit: bit, mask: m_nearWords.GetSpan().Slice(start: block.NearWord, length: shape.Words));

                    m_nearTables[table++] = new SubCellSlots(First: total, Places: places);
                    total += BitOperations.PopCount(value: places);
                }
            }
        }
        foreach (var _ in Initialize(m_nearSlots, total, -1)) { yield return false; }
    }

    // The sub-cells of a cell measured in two rounds (RefineNear). Along each axis Step is twice Stride when the split is
    // even and at least four, and Stride otherwise. Their corners are the first round's samples. The cell's mask
    // (m_nearWords) holds a bit per sub-cell (Bit), x
    // fastest, in Words words. Every reader of a two-round cell's sub-cells and mask takes their sizes from this shape.
    // Each step is a power of two.
    private readonly record struct NearShape(SdfLatticeAxes Step, SdfLatticeAxes Count, SdfLatticeAxes Stride) {
        // The shape of a cell of stride `stride` under the finest split `factor`.
        public static NearShape Of(SdfLatticeAxes factor, SdfLatticeAxes stride) {
            var split = (factor / stride);
            var step = new SdfLatticeAxes(X: StepAlong(split: split.X, stride: stride.X), Y: StepAlong(split: split.Y, stride: stride.Y), Z: StepAlong(split: split.Z, stride: stride.Z));

            return new(Count: (factor / step), Step: step, Stride: stride);
        }
        public static int StepAlong(int split, int stride) => (((split >= 4) && ((split & 1) == 0)) ? (2 * stride) : stride);
        public (int X, int Y, int Z) StartOf(int bit) {
            var (x, y, z) = At(bit: bit);
            return ((x * Step.X), (y * Step.Y), (z * Step.Z));
        }
        public int FirstMeasured(int lx, int ly, int lz, ReadOnlySpan<ulong> mask) {
            var (low, high) = Holding(lx: lx, ly: ly, lz: lz);
            foreach (var (x, y, z) in BoxCells3.Range(high: high, low: low)) {
                var bit = Bit(x: x, y: y, z: z);

                if (BitWords.Contains(index: bit, words: mask)) { return bit; }
            }
            return -1;
        }
        public uint OffGridPlaces(int bit, ReadOnlySpan<ulong> mask) {
            var (bx, by, bz) = StartOf(bit: bit);
            var counts = (Step / Stride);
            var places = 0u;

            for (var z = 0; (z <= counts.Z); z++) {
                for (var y = 0; (y <= counts.Y); y++) {
                    for (var x = 0; (x <= counts.X); x++) {
                        if (((x == 1) && (counts.X == 2)) || ((y == 1) && (counts.Y == 2)) || ((z == 1) && (counts.Z == 2))) {
                            if (FirstMeasured(lx: (bx + (x * Stride.X)), ly: (by + (y * Stride.Y)), lz: (bz + (z * Stride.Z)), mask: mask) == bit) {
                                places |= (1u << LocalBit(x: x, y: y, z: z));
                            }
                        }
                    }
                }
            }
            return places;
        }
        public static int LocalBit(int x, int y, int z) => BoxCells3.Flatten(height: 3, width: 3, x: x, y: y, z: z);

        public int SubCells => Count.Product;
        public int Words => BitWords.WordsFor(members: SubCells);

        // The bit of sub-cell (x, y, z), and the sub-cell of a bit.
        public int Bit(int x, int y, int z) => BoxCells3.Flatten(x: x, y: y, z: z, width: Count.X, height: Count.Y);
        public (int X, int Y, int Z) At(int bit) => ((bit % Count.X), ((bit / Count.X) % Count.Y), (bit / (Count.X * Count.Y)));
        // The sub-cells whose closed boxes hold the cell's place (lx, ly, lz), 0 through the finest split along each axis:
        // an inclusive box of them.
        public ((int X, int Y, int Z) Low, (int X, int Y, int Z) High) Holding(int lx, int ly, int lz) {
            var (lowX, highX) = SpansHolding(at: lx, count: Count.X, quotient: (lx >> BitOperations.TrailingZeroCount(value: Step.X)), span: Step.X);
            var (lowY, highY) = SpansHolding(at: ly, count: Count.Y, quotient: (ly >> BitOperations.TrailingZeroCount(value: Step.Y)), span: Step.Y);
            var (lowZ, highZ) = SpansHolding(at: lz, count: Count.Z, quotient: (lz >> BitOperations.TrailingZeroCount(value: Step.Z)), span: Step.Z);

            return ((lowX, lowY, lowZ), (highX, highY, highZ));
        }
        // Adds `sign` (NearSign) to the signs, a byte per sub-cell, of every sub-cell in the box from `low` to `high`.
        public void Mark(Span<byte> signs, byte sign, (int X, int Y, int Z) low, (int X, int Y, int Z) high) {
            foreach (var (x, y, z) in BoxCells3.Range(high: high, low: low)) {
                signs[Bit(x: x, y: y, z: z)] |= sign;
            }
        }
    }

    // A value's reading in a sub-cell's signs: NearInside below zero, NearOutside unless surely inside (SureInside), so a
    // doubtful value reads both and a value that is not a number reads outside.
    private static byte NearSign(float value) => ((byte)(((value < 0f) ? NearInside : 0) | ((!(value < SureInside)) ? NearOutside : 0)));

    // RefineNear's test's workspace for cells of up to `most` sub-cells along each axis, charged to the lattice's observer:
    // the first round's samples of one cell (the corners of its sub-cells), each one's second difference along each axis,
    // and per sub-cell its smallest value in magnitude and the signs read in its closed box (NearInside | NearOutside).
    private readonly struct NearScratch(IAllocator? allocator, SdfLatticeAxes most, IAllocationObserver? observer) : IDisposable {
        public OwnedBuffer<float> Grid { get; } = OwnedBuffer<float>.OfLength(allocator: allocator, clear: false, length: GridPlaces(factor: most), observer: observer);
        public OwnedBuffer<float> Bends { get; } = OwnedBuffer<float>.OfLength(allocator: allocator, clear: false, length: (3 * GridPlaces(factor: most)), observer: observer);
        public OwnedBuffer<float> Smallest { get; } = OwnedBuffer<float>.OfLength(allocator: allocator, clear: false, length: most.Product, observer: observer);
        public OwnedBuffer<byte> Signs { get; } = OwnedBuffer<byte>.OfLength(allocator: allocator, clear: false, length: most.Product, observer: observer);

        public void Dispose() {
            Grid.Dispose();
            Bends.Dispose();
            Smallest.Dispose();
            Signs.Dispose();
        }
    }

    private const byte NearInside = 1;
    private const byte NearOutside = 2;

    // Sets, in two-round cell `cell`'s mask `near`, of the cell's `shape`, the sub-cells its second round measures
    // (RefineNear's test), from the first round's values, in `scratch`.
    private void NearSubCells(int cell, NearShape shape, Span<ulong> near, in NearScratch scratch) {
        var factor = m_factors;

        var (step, count) = (shape.Step, shape.Count);
        // The first round's samples along each axis: the sub-cells' corners.
        var (sideX, sideY, sideZ) = ((count.X + 1), (count.Y + 1), (count.Z + 1));
        var corners = ((sideX * sideY) * sideZ);

        var (cx, cy, cz) = m_band.CellOf(index: cell);
        var grid = scratch.Grid.AsSpan(length: corners, start: 0);
        var bends = scratch.Bends.AsSpan(length: (3 * corners), start: 0);
        var smallest = scratch.Smallest.AsSpan(length: shape.SubCells, start: 0);
        var signs = scratch.Signs.AsSpan(length: shape.SubCells, start: 0);

        int At(int i, int j, int k) => BoxCells3.Flatten(height: sideY, width: sideX, x: i, y: j, z: k);

        for (var k = 0; (k < sideZ); k++) {
            for (var j = 0; (j < sideY); j++) {
                for (var i = 0; (i < sideX); i++) {
                    var (lx, ly, lz) = ((i * step.X), (j * step.Y), (k * step.Z));

                    grid[At(i: i, j: j, k: k)] = ((OnCellFace(at: lx, factor: factor.X) && OnCellFace(at: ly, factor: factor.Y) && OnCellFace(at: lz, factor: factor.Z))
                        ? ValueAt(x: (cx + (lx / factor.X)), y: (cy + (ly / factor.Y)), z: (cz + (lz / factor.Z)))
                        : MeasuredValue(slot: FineSlot(cx: cx, cy: cy, cz: cz, lx: lx, ly: ly, lz: lz)));
                }
            }
        }
        // A corner's second difference along each axis, about the nearest place inside the cell that has a neighbour on
        // either side: a stencil the cell holds, so a sheet that kinks the field between two of its samples reads in one.
        for (var k = 0; (k < sideZ); k++) {
            for (var j = 0; (j < sideY); j++) {
                for (var i = 0; (i < sideX); i++) {
                    var (bi, bj, bk) = (Math.Clamp(value: i, min: 1, max: Math.Max(val1: 1, val2: (count.X - 1))), Math.Clamp(value: j, min: 1, max: Math.Max(val1: 1, val2: (count.Y - 1))), Math.Clamp(value: k, min: 1, max: Math.Max(val1: 1, val2: (count.Z - 1))));
                    var at = (3 * At(i: i, j: j, k: k));

                    bends[at] = ((count.X < 2) ? 0f : MathF.Abs(x: ((grid[At(i: (bi - 1), j: j, k: k)] - (2f * grid[At(i: bi, j: j, k: k)])) + grid[At(i: (bi + 1), j: j, k: k)])));
                    bends[(at + 1)] = ((count.Y < 2) ? 0f : MathF.Abs(x: ((grid[At(i: i, j: (bj - 1), k: k)] - (2f * grid[At(i: i, j: bj, k: k)])) + grid[At(i: i, j: (bj + 1), k: k)])));
                    bends[(at + 2)] = ((count.Z < 2) ? 0f : MathF.Abs(x: ((grid[At(i: i, j: j, k: (bk - 1))] - (2f * grid[At(i: i, j: j, k: bk)])) + grid[At(i: i, j: j, k: (bk + 1))])));
                }
            }
        }

        // Per sub-cell, whether a value in its closed box reads inside (NearInside), and whether one is not surely inside
        // (NearOutside; a doubtful value both); and its smallest magnitude.
        smallest.Fill(value: float.PositiveInfinity);
        signs.Clear();

        static void Read(NearShape shape, Span<float> smallest, Span<byte> signs, float value, (int X, int Y, int Z) low, (int X, int Y, int Z) high) {
            var magnitude = MathF.Abs(x: value);

            shape.Mark(high: high, low: low, sign: NearSign(value: value), signs: signs);
            foreach (var (x, y, z) in BoxCells3.Range(high: high, low: low)) {
                var sub = shape.Bit(x: x, y: y, z: z);

                smallest[sub] = MathF.Min(x: smallest[sub], y: magnitude);
            }
        }
        for (var k = 0; (k < sideZ); k++) {
            for (var j = 0; (j < sideY); j++) {
                for (var i = 0; (i < sideX); i++) {
                    Read(high: (Math.Min(val1: i, val2: (count.X - 1)), Math.Min(val1: j, val2: (count.Y - 1)), Math.Min(val1: k, val2: (count.Z - 1))), low: (Math.Max(val1: 0, val2: (i - 1)), Math.Max(val1: 0, val2: (j - 1)), Math.Max(val1: 0, val2: (k - 1))), shape: shape, signs: signs, smallest: smallest, value: grid[At(i: i, j: j, k: k)]);
                }
            }
        }
        // A neighbour measured at a finer stride than the first round's holds samples on this cell's faces between its
        // corners, each read by the sub-cells whose closed box holds it.
        if (FinerBeside(cell: cell, step: step)) {
            Span<int> place = stackalloc int[3];

            for (var axis = 0; (axis < 3); axis++) {
                var u = ((axis + 1) % 3);
                var v = ((axis + 2) % 3);

                for (var face = 0; (face <= 1); face++) {
                    place[axis] = (face * factor[axis]);
                    for (var j = 0; (j <= factor[v]); j++) {
                        place[v] = j;
                        for (var i = 0; (i <= factor[u]); i++) {
                            if (((i & (step[u] - 1)) | (j & (step[v] - 1))) == 0) { continue; }
                            place[u] = i;
                            var (lx, ly, lz) = (place[0], place[1], place[2]);
                            if (FineSlot(cx: cx, cy: cy, cz: cz, lx: lx, ly: ly, lz: lz) is not (var slot and >= 0)) { continue; }

                            var (low, high) = shape.Holding(lx: lx, ly: ly, lz: lz);
                            Read(high: high, low: low, shape: shape, signs: signs, smallest: smallest, value: MeasuredValue(slot: slot));
                        }
                    }
                }
            }
        }

        for (var bk = 0; (bk < count.Z); bk++) {
            for (var bj = 0; (bj < count.Y); bj++) {
                for (var bi = 0; (bi < count.X); bi++) {
                    var sub = shape.Bit(x: bi, y: bj, z: bk);

                    var (bendX, bendY, bendZ) = (0f, 0f, 0f);

                    for (var corner = 0; (corner < 8); corner++) {
                        var at = (3 * At(i: (bi + (corner & 1)), j: (bj + ((corner >> 1) & 1)), k: (bk + ((corner >> 2) & 1))));

                        (bendX, bendY, bendZ) = (MathF.Max(x: bendX, y: bends[at]), MathF.Max(x: bendY, y: bends[(at + 1)]), MathF.Max(x: bendZ, y: bends[(at + 2)]));
                    }

                    // A comparison with a value that is not finite fails, and measures the sub-cell.
                    if (MayCross(signs: signs[sub], nearest: smallest[sub], bendX: bendX, bendY: bendY, bendZ: bendZ)) { BitWords.Add(index: sub, words: near); }
                }
            }
        }
    }
    // Sets, in the mask (m_nearWords' `words`) of each two-round cell a gap region holds, every sub-cell a gap region's
    // support meets. The support holds the air between the gap's two faces, which the first round's samples can step
    // over, and in a stack of solids each solid's field kinks the other way at its own middle, which can cancel the gap's
    // kink in a second difference (NearSubCells' test), so only the support says where the gap passes.
    private IEnumerable<bool> GapSubCells() {
        var progress = 0;
        var cellHalf = (0.5f * m_cell);

        foreach (var (support, low, high) in m_gapSupports) {
            var cellReach = support.Reach(half: cellHalf);

            foreach (var (x, y, z) in BoxCells3.Range(high: high, low: low)) {
                if ((++progress & 63) == 0) { yield return false; }
                // A cell the band keeps no state for is measured by no round.
                var cell = CellIndex(x: x, y: y, z: z);
                var corner = (m_origin + (new Vector3(x: x, y: y, z: z) * m_cell));

                if ((cell < 0) || (m_cellBlocks[cell] is not (var block and >= 0)) || (m_blocks[block].NearWord is not (var at and >= 0)) ||
                    !BitWords.Contains(index: block, words: m_blockGaps.GetSpan()) || !support.Meets(center: (corner + cellHalf), reach: cellReach)) {
                    continue;
                }

                var shape = NearShape.Of(factor: m_factors, stride: StrideOf(cell: cell));
                var near = m_nearWords.GetSpan().Slice(length: shape.Words, start: at);
                // A sub-cell's extent along each axis, in the lattice's frame.
                var extent = (new Vector3(x: shape.Step.X, y: shape.Step.Y, z: shape.Step.Z) * ContourCell);
                var reach = support.Reach(half: (0.5f * extent));

                for (var k = 0; (k < shape.Count.Z); k++) {
                    for (var j = 0; (j < shape.Count.Y); j++) {
                        for (var i = 0; (i < shape.Count.X); i++) {
                            if (support.Meets(center: (corner + (new Vector3(x: (i + 0.5f), y: (j + 0.5f), z: (k + 0.5f)) * extent)), reach: reach)) { BitWords.Add(index: shape.Bit(x: i, y: j, z: k), words: near); }
                        }
                    }
                }
            }
        }
    }
    // Use the same test before both refinement rounds. Only a box of one sign whose closest sample
    // clears four times the estimated smooth interpolation error can skip its next grid.
    private static bool MayCross(byte signs, float nearest, float bendX, float bendY, float bendZ) =>
        ((signs == (NearInside | NearOutside)) || !(nearest > (0.5f * ((bendX + bendY) + bendZ))));
    // Whether a place along one axis of a cell, 0 through `factor`, lies on one of the cell's two faces across that axis.
    private static bool OnCellFace(int at, int factor) => ((at == 0) || (at == factor));
    // Whether a measured cell beside two-round cell `cell`, across a face, edge or corner, measures at a stride finer than
    // `step`, the cell's first round: only such a cell holds samples on this cell's faces between its sub-cells' corners.
    private bool FinerBeside(int cell, SdfLatticeAxes step) {
        foreach (var (x, y, z) in CellsAround(cell: cell)) {
            var beside = CellIndex(x: x, y: y, z: z);

            if ((beside == cell) || (m_cellBlocks[beside] < 0)) { continue; }
            var nearby = CoarsestStride(cell: beside);

            if ((nearby.X < step.X) || (nearby.Y < step.Y) || (nearby.Z < step.Z)) { return true; }
        }

        return false;
    }
    // Number in traversal order. Every holder that measures a shared place writes the same number in its own grid.
    private bool NumberPlace(int cx, int cy, int cz, int lx, int ly, int lz, int block) {
        var factor = m_factors;
        var faceX = OnCellFace(at: lx, factor: factor.X);
        var faceY = OnCellFace(at: ly, factor: factor.Y);
        var faceZ = OnCellFace(at: lz, factor: factor.Z);

        if (faceX && faceY && faceZ) { return false; }

        ref var slot = ref SlotIn(block: block, lx: lx, ly: ly, lz: lz);

        if ((faceX || faceY || faceZ) && (FineSlot(cx: cx, cy: cy, cz: cz, lx: lx, ly: ly, lz: lz) is var existing and >= 0)) {
            slot = existing;
            return false;
        }

        slot = m_fineKeys.Length;
        m_fineKeys.Add(item: FineKey(x: ((cx * factor.X) + lx), y: ((cy * factor.Y) + ly), z: ((cz * factor.Z) + lz)));
        return true;
    }
    // The widest stride the measured cell interpolates at, or zero for an unmeasured cell.
    private SdfLatticeAxes CoarsestStride(int cell) {
        var block = m_cellBlocks[cell];

        return ((block < 0) ? default : UnpackStride(packed: (m_blocks[block].AllNear ? m_blocks[block].StrideShifts : m_blocks[block].GridShifts)));
    }
    // At a shared sub-cell boundary, a measured sub-cell supplies the interpolation grid.
    private SdfLatticeAxes StrideAt(int block, int lx, int ly, int lz) {
        ref readonly var header = ref m_blocks[block];
        var stride = header.Stride;

        if (!header.InterpolatesNear) { return stride; }

        var shape = NearGrid(block: header);
        var near = m_nearWords.AsSpan(start: header.NearWord, length: shape.Words);

        return ((shape.FirstMeasured(lx: lx, ly: ly, lz: lz, mask: near) >= 0) ? stride : shape.Step);
    }
    // Opens the round of fine samples numbered from slot `first` to the last: sizes the values and materials its answers
    // land in (AnswerRefinement counts its runs from `first`, keeping every earlier round's) and returns the round's
    // points, in the lattice's frame with weight one, in m_points.
    private IEnumerable<bool> Round(int first) {
        var fineSamples = m_fineKeys.Length;
        var count = (fineSamples - first);

        m_roundStart = first;
        foreach (var _ in Initialize(m_fineValues, fineSamples, preserve: true)) { yield return false; }
        foreach (var _ in Initialize(m_fineMaterials, fineSamples, preserve: true)) { yield return false; }
        m_points.Resize(clear: false, length: count, preserve: false);
        if (Certificate.Enabled) { m_roundSlots.Resize(count, clear: false, preserve: false); }

        yield return false;
        var fine = ContourCell;
        var issued = 0;

        for (var at = 0; (at < count); at++) {
            var (fx, fy, fz) = FineCoordinates(key: m_fineKeys[(first + at)]);

            if ((at & 255) == 0) { yield return false; }
            if (Certificate.Enabled) {
                if (CertifyFine(fine: fine, first: (first == 0), fx: fx, fy: fy, fz: fz, slot: (first + at))) { continue; }
                m_roundSlots[issued] = (first + at);
            }
            m_points[issued++] = new Vector4(value: (m_origin + (new Vector3(x: fx, y: fy, z: fz) * fine)), w: 1f);
        }

        CertifiedSamples += (count - issued);
        RefinedPoints = m_points.Memory[..issued];
    }
    // A signed distance bound is sufficient only when every incident edge stays clear. A shared
    // sample on an interpolated grid could affect another edge as well, and a first-round value
    // controls the curvature test for the next round. Keep exact values for both, and for the
    // sheets, glyphs and multiple patches whose topology is decided by the full stencil.
    private bool CertifyFine(int fx, int fy, int fz, int slot, Vector3 fine, bool first) {
        var (x, y, z, lx, ly, lz) = FineCell(x: fx, y: fy, z: fz);
        foreach (var (cx, cy, cz) in HoldersOf(cx: x, cy: y, cz: z, lx: lx, ly: ly, lz: lz)) {
            var block = BlockOfCell(x: cx, y: cy, z: cz);

            if (block < 0) { return false; }
            ref readonly var holder = ref m_blocks[block];

            if (holder.Protected || (holder.Stride != SdfLatticeAxes.One) || (first && (holder.NearWord >= 0))) { return false; }
        }
        var factors = m_factors;
        var local = (new Vector3(x: lx, y: ly, z: lz) * fine);
        var clear = VectorFunctions.MaxComponent(value: fine);
        var closest = (((2 * lx) >= factors.X) ? 1 : 0) | (((2 * ly) >= factors.Y) ? 2 : 0) | (((2 * lz) >= factors.Z) ? 4 : 0);

        for (var index = 0; (index < 8); index++) {
            var corner = index ^ closest;

            var (dx, dy, dz) = (corner & 1, (corner >> 1) & 1, (corner >> 2) & 1);
            var near = ValueAt(x: (x + dx), y: (y + dy), z: (z + dz));
            var room = (((MathF.Abs(x: near) * Certificate.StepScale) - clear) - Certificate.Padding);

            if (!(room > 0f)) { continue; }
            var delta = (local - (new Vector3(x: dx, y: dy, z: dz) * m_cell));

            if ((delta.LengthSquared() >= (room * room)) ||
                !Certificate.TryCertified(sample: near, distance: delta.Length(), offset: 0f, value: out var value) ||
                !((MathF.Abs(x: value) * Certificate.StepScale) > clear)) { continue; }

            m_fineValues[slot] = value;
            m_fineMaterials[slot] = MaterialOf(x: (x + dx), y: (y + dy), z: (z + dz));
            return true;
        }
        return false;
    }

    // The order Plan serves regions in: gap regions first, then by fewest cells, then by index.
    private readonly record struct RegionOrder(bool[] Gaps, List<int>[] Cells) : IComparer<int> {
        public int Compare(int a, int b) => ((Gaps[a] != Gaps[b])
            ? Gaps[b].CompareTo(value: Gaps[a])
            : ((Cells[a].Count != Cells[b].Count) ? Cells[a].Count.CompareTo(value: Cells[b].Count) : a.CompareTo(value: b)));
    }

    // A per-cell table, numbered as the band numbers cells, laid over every cell of the lattice in index order, x fastest:
    // a diagnostic's view, in which a cell the band keeps no state for reads unflagged.
    private bool[] WholeCells<T>(OwnedBuffer<T> cells, Func<T, bool> flagged) where T : unmanaged {
        var (cellsX, cellsY) = ((m_samplesX - 1), (m_samplesY - 1));
        var whole = new bool[((cellsX * cellsY) * (m_samplesZ - 1))];

        if (cells.Length == 0) { return whole; }
        foreach (var (cell, x, y, z) in m_band.Cells()) { whole[(x + (cellsX * (y + (cellsY * z))))] = flagged(cells[cell]); }
        return whole;
    }
    private static SdfLatticeAxes Along(int axis, int split) =>
        new(X: ((axis == 0) ? split : 0), Y: ((axis == 1) ? split : 0), Z: ((axis == 2) ? split : 0));
    // Map every reference axis to the split that reaches its spacing in each direction.
    private SdfLatticeAxes Needs(SdfLatticeAxes requests, int refinement) {
        int AlongAxis(int axis) {
            int From(int reference) {
                var split = Math.Min(val1: requests[reference], val2: refinement);
                var side = ((double)m_cell[axis]);
                var width = ((double)m_cell[reference]);

                return ((int)Math.Ceiling(a: ((split * Math.Min(val1: side, val2: width)) / width)));
            }
            return Math.Max(val1: From(reference: 0), val2: Math.Max(val1: From(reference: 1), val2: From(reference: 2)));
        }
        return new SdfLatticeAxes(X: AlongAxis(axis: 0), Y: AlongAxis(axis: 1), Z: AlongAxis(axis: 2));
    }
    // The common-stride grids bound the admitted sample count. The final plan can measure any nested subset of them.
    private static (int Stride, SdfLatticeAxes Factors) SplitOf(SdfLatticeAxes needs, int refinement) {
        var stride = StrideReaching(factor: refinement, split: needs.Max);

        int Factor(int needed) {
            var factor = refinement;

            while (((factor & 1) == 0) && (((factor / 2) / AxisStride(factor: (factor / 2), stride: stride)) >= needed)) { factor /= 2; }
            return factor;
        }
        return (stride, new SdfLatticeAxes(X: Factor(needed: needs.X), Y: Factor(needed: needs.Y), Z: Factor(needed: needs.Z)));
    }
    private static int StrideReaching(int factor, int split) {
        var stride = factor.LowestSetBit();

        while ((stride > 1) && ((factor / stride) < split)) { stride >>= 1; }
        return stride;
    }

    private const int StrideOrderShift = 15;
    private const int StrideOrderMask = ~((1 << StrideOrderShift) - 1);

    // At a face, all possible interpolation grids must be nested on its two tangential axes. Equal admitted
    // strides share a tangential grid. Otherwise the finer cell's first grid is at least as fine as the
    // coarser cell's final grid. A reduction stays within the finer cell's admitted grid, even on an axis
    // that takes two rounds. Run in cell order until every face agrees.
    private IEnumerable<bool> NarrowFaceGrids(OwnedBuffer<bool> measured, OwnedBuffer<int> cells, SdfLatticeAxes factors) {
        var (cellsX, cellsY, cellsZ) = ((m_samplesX - 1), (m_samplesY - 1), (m_samplesZ - 1));
        bool changed;

        do {
            changed = false;
            for (var index = 0; (index < cells.Length); index++) {
                if ((index & 127) == 0) { yield return false; }
                var cell = cells[index];
                var strides = m_planStrides.GetSpan();

                var (x, y, z) = m_band.CellOf(index: cell);

                // A measured cell's face neighbours lie within the band's reach (SdfLatticeBand.CellReach).
                if (((x + 1) < cellsX) && (CellIndex(x: (x + 1), y: y, z: z) is var east) && measured[east]) { changed |= Narrow(first: cell, grids: strides, second: east, u: 1, v: 2); }
                if (((y + 1) < cellsY) && (CellIndex(x: x, y: (y + 1), z: z) is var north) && measured[north]) { changed |= Narrow(first: cell, grids: strides, second: north, u: 0, v: 2); }
                if (((z + 1) < cellsZ) && (CellIndex(x: x, y: y, z: (z + 1)) is var up) && measured[up]) { changed |= Narrow(first: cell, grids: strides, second: up, u: 0, v: 1); }
            }
        } while (changed);

        bool Narrow(Span<int> grids, int first, int second, int u, int v) {
            var aOrder = grids[first] & StrideOrderMask;
            var bOrder = grids[second] & StrideOrderMask;

            if (aOrder > bOrder) { (first, second, aOrder, bOrder) = (second, first, bOrder, aOrder); }
            var a = UnpackStride(packed: grids[first]);
            var b = UnpackStride(packed: grids[second]);
            var beforeA = a;
            var beforeB = b;

            if (aOrder == bOrder) {
                var (su, sv) = (Math.Min(val1: a[u], val2: b[u]), Math.Min(val1: a[v], val2: b[v]));
                a = a.WithAxis(axis: u, count: su).WithAxis(axis: v, count: sv);
                b = b.WithAxis(axis: u, count: su).WithAxis(axis: v, count: sv);
            } else {
                a = a.WithAxis(axis: u, count: Reach(axis: u, stride: a[u], ceiling: b[u])).WithAxis(axis: v, count: Reach(axis: v, stride: a[v], ceiling: b[v]));
            }
            if ((a == beforeA) && (b == beforeB)) { return false; }
            grids[first] = PackStride(stride: a) | aOrder;
            grids[second] = PackStride(stride: b) | bOrder;
            return true;
        }
        int Reach(int axis, int stride, int ceiling) {
            stride = Math.Min(val1: stride, val2: ceiling);
            return ((NearShape.StepAlong(split: (factors[axis] / stride), stride: stride) <= ceiling) ? stride : (stride / 2));
        }
    }
    private static int AxisStride(int factor, int stride) => Math.Min(val1: stride, val2: factor.LowestSetBit());
    private static SdfLatticeAxes CellStrides(SdfLatticeAxes factors, int stride) =>
        new(X: AxisStride(factor: factors.X, stride: stride), Y: AxisStride(factor: factors.Y, stride: stride), Z: AxisStride(factor: factors.Z, stride: stride));
    private static int PackStride(SdfLatticeAxes stride) => BitOperations.Log2(value: ((uint)stride.X)) |
        (BitOperations.Log2(value: ((uint)stride.Y)) << 5) | (BitOperations.Log2(value: ((uint)stride.Z)) << 10);
    private static SdfLatticeAxes UnpackStride(int packed) =>
        new(X: (1 << (packed & 31)), Y: (1 << ((packed >> 5) & 31)), Z: (1 << (packed >> 10)));
    private SdfLatticeAxes StrideOf(int cell) =>
        ((m_cellBlocks[cell] is var block and >= 0) ? m_blocks[block].Stride : SdfLatticeAxes.One);
    // Frees the plan's masks, and with `thin` the thin cells' map and the gap regions' supports, which a lattice that
    // refines nothing has no use for.
    private void FreePlan(bool thin = true) {
        m_planEssential.Free();
        m_planStrides.Free();
        m_planHeld.Free();
        m_planThinSplit.Free();
        m_planTrial.Free();
        m_planChosen.Free();
        m_planMeasured = null;
        if (thin) {
            m_thin.Free();
            ForgetGaps();
        }
    }
    // Lets go of the gap regions' supports and of which blocks a gap region holds once no round reads them.
    private void ForgetGaps() {
        m_gapSupports = [];
        m_blockGaps.Free();
    }

    // A gap region's support (SdfLatticeRegion.Gap) as the lattice tests its boxes against it: the support's centre, its
    // half extents along its own axes and the turn into its frame. A box of the lattice's frame may meet the support only
    // where its centre, turned into the support's frame, lies within the support's half extents grown by the box's along
    // the support's axes (Reach). The test separates along the support's axes alone, so it may name a box the support
    // misses, never the reverse; a value that is not a number meets.
    private readonly record struct GapSupport(Vector3 Center, Vector3 Half, Quaternion Inverse) {
        public static GapSupport Of((Vector3 Center, Vector3 Half, Quaternion Rotation, Vector3 Normal) gap) => new(Center: gap.Center, Half: gap.Half, Inverse: Quaternion.Conjugate(value: gap.Rotation));
        // The support's half extents grown by those of a box of the lattice's frame with half extents `half`, along the
        // support's axes.
        public Vector3 Reach(Vector3 half) => (Half + VectorFunctions.OrientedHalfExtent(
            axisX: Vector3.Transform(value: Vector3.UnitX, rotation: Inverse),
            axisY: Vector3.Transform(value: Vector3.UnitY, rotation: Inverse),
            axisZ: Vector3.Transform(value: Vector3.UnitZ, rotation: Inverse),
            halfExtent: half
        ));
        // Whether a box of the lattice's frame centred at `center`, whose Reach is `reach`, may meet the support.
        public bool Meets(Vector3 center, Vector3 reach) {
            var offset = Vector3.Abs(value: Vector3.Transform(value: (center - Center), rotation: Inverse));

            return !((offset.X > reach.X) || (offset.Y > reach.Y) || (offset.Z > reach.Z));
        }
    }

    /// <summary>Returns the most bytes a lattice over a band holds from its construction through its <see cref="Plan"/>:
    /// the per-cell masks the plan's choice reads and keeps, a cell the band keeps each (<see cref="SdfLatticeBand.CellCapacity"/>).
    /// A region's cell list adds four bytes a cell it covers, counted once here; regions that overlap may hold more. The
    /// samples are the caller's (<see cref="SdfLatticeSamples.BytesOf"/>), and no gradient is held before the surface rows
    /// are listed.</summary>
    /// <param name="band">The band.</param>
    /// <returns>The bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="band"/> is <see langword="null"/>.</exception>
    public static long PlanBytes(SdfLatticeBand band) {
        ArgumentNullException.ThrowIfNull(argument: band);

        return (((long)band.CellCapacity) * PlanBytesPerCell);
    }

    // The per-cell flags, wanted and counted splits, counted samples and the region entry.
    private const int PlanBytesPerCell = (((4 * sizeof(bool)) + (4 * sizeof(byte))) + (7 * sizeof(int)));

    /// <summary>Gets the most bytes the lattice holds in tables that span its whole volume rather than its band: its cells'
    /// crossing marks with their scratch, under a byte a sample, and, once a <see cref="Plan"/> refines it, the fine
    /// samples' sign cache and one index per coarse cell word for ranking mixed cells.</summary>
    public long VolumeBytes => ((m_count + m_planSignBytes) + ((m_planFactor < 2) ? 0L :
        (((((long)sizeof(int)) * BitWords.WordsFor(members: (m_samplesX - 1))) * (m_samplesY - 1)) * (m_samplesZ - 1))));

    private long m_planSignBytes;

    // Whether FineInside caches the fine samples' signs, for a plan's factors along each axis, its split, the ordinary
    // split and its fine samples: a sparse gap plan can fit while a dense cache over its entire virtual lattice would
    // dwarf it.
    private bool CachesSigns(SdfLatticeAxes factors, int ordinary, int split, long fine) {
        var places = FinePlaces(factors: factors);

        return ((places <= int.MaxValue) && ((split <= ordinary) || (places <= (16L * (fine + m_count)))));
    }
    // The places of the fine lattice a refinement by `factors` reads: every coarse cell split by them, its faces shared.
    private long FinePlaces(SdfLatticeAxes factors) => ((((((long)(m_samplesX - 1)) * factors.X) + 1) * ((((long)(m_samplesY - 1)) * factors.Y) + 1)) * ((((long)(m_samplesZ - 1)) * factors.Z) + 1));
    // A dense sign plane uses two bits per place. A virtual volume keeps only the two
    // faces of the Z layer being crossed in one coarse cell, bounded even for a huge gap.
    private static int CrossingWindow(SdfLatticeAxes factors) =>
        ((int)Math.Min(val1: 32768L, val2: ((2L * (factors.X + 1L)) * (factors.Y + 1L))));
    private long SignBytes(SdfLatticeAxes factors, int ordinary, int split, long fine) =>
        (CachesSigns(factors: factors, fine: fine, ordinary: ordinary, split: split) ? ((2L * sizeof(ulong)) * FinePlaces(factors: factors).CeilingDivide(divisor: 64L))
            : (sizeof(long) * CrossingWindow(factors: factors)));

    /// <summary>Returns the most fine samples <see cref="Refine"/> measures in a lattice over a band: every cell the band
    /// keeps split <paramref name="factor"/> times along each axis, less its coarse corners, at most
    /// <see cref="MaxFineSamples"/>; zero for a factor that refines nothing. Only a cell the band keeps is ever measured.</summary>
    /// <param name="band">The band.</param>
    /// <param name="factor">The fine cells along each axis of a coarse cell the refinement asks for.</param>
    /// <returns>The bound.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="band"/> is <see langword="null"/>.</exception>
    public static int FineSampleBound(SdfLatticeBand band, int factor) {
        ArgumentNullException.ThrowIfNull(argument: band);
        if (factor < 2) { return 0; }

        var perCell = ((((((long)factor) + 1) * (factor + 1)) * (factor + 1)) - 8);

        return ((int)Math.Min(val1: MaxFineSamples, val2: (((long)band.CellCapacity) * perCell)));
    }
    /// <summary>Returns, per sample of a lattice, whether it is one of a pair along an axis that a sheet or gap thinner
    /// than the spacing passes between: the four samples along the line are of one sign, the field falls toward the pair
    /// from both sides and the falls, extended, meet strictly below the surface between them, as a sheet's do by half
    /// its thickness and a solid's edge a line grazes never does (<see cref="Refine"/> admits the grazed edge and tells
    /// it apart by the lines beside; this test reads one line alone). The field's change over a step is measured against
    /// its own steepest step among the four, since a bound's field changes by less than a step's length over a step. A
    /// plate lying between two sample rows of a lattice whose long axes are sampled coarsely is found this way where no
    /// edge changes sign.</summary>
    /// <param name="values">The lattice's values, x fastest.</param>
    /// <param name="dims">The samples along each axis.</param>
    /// <param name="cell">The spacing along each axis, in world units.</param>
    /// <param name="near">The field magnitude within which a sample is kept on its own: a pair with such a sample is
    /// left to it, since the sheet lies in that sample's cell already. Zero names every pair.</param>
    /// <param name="nearAt">The magnitude within which each sample is kept on its own, where its field's local modulus
    /// sets it (<see cref="SdfLatticeAdmission.Samples"/>), in place of <paramref name="near"/>: the caller keeps a sample by
    /// the same reach, so a pair is left only to a sample the caller keeps. <see langword="null"/> for
    /// <paramref name="near"/> everywhere.</param>
    /// <returns>One mask per sample: bit 0, 1 or 2 set for each axis along which the sample is one of such a pair, so a
    /// sample in no pair reads zero.</returns>
    /// <exception cref="ArgumentException"><paramref name="values"/> does not hold <paramref name="dims"/>'s
    /// samples.</exception>
    public static byte[] SheetsBetween(ReadOnlySpan<float> values, (int X, int Y, int Z) dims, Vector3 cell, float near = 0f, SdfAdmissionReach? nearAt = null) {
        var scan = new SheetScan(cell: cell, dims: dims, near: near, nearAt: nearAt);

        while (!scan.Advance(values: values, budget: WorkBudget.Unbounded)) { }
        return scan.Between;
    }

    // A line owns each pair on its axis. Only the next line and the accumulated direction mask survive a turn.
    public sealed class SheetScan((int X, int Y, int Z) dims, Vector3 cell, float near, SdfAdmissionReach? nearAt) {
        private readonly int[] m_counts = [dims.X, dims.Y, dims.Z];
        private readonly int[] m_strides = [1, dims.X, (dims.X * dims.Y)];
        private readonly float[] m_spacing = [cell.X, cell.Y, cell.Z];

        private int m_axis;
        private int m_start;

        public byte[] Between { get; private set; } = [];

        public bool Advance(ReadOnlySpan<float> values, WorkBudget budget) {
            if (values.Length != ((dims.X * dims.Y) * dims.Z)) {
                throw new ArgumentException(message: $"The lattice holds {values.Length} values for {dims.X}×{dims.Y}×{dims.Z} samples.", paramName: nameof(values));
            }

            if (Between.Length == 0) { Between = new byte[values.Length]; }
            var between = Between;
            var rows = 0;

            for (; (m_axis < 3); m_axis++, m_start = 0) {
                var axis = m_axis;

                var (stride, n, h) = (m_strides[axis], m_counts[axis], m_spacing[axis]);

                if (n < 4) { continue; }
                for (; (m_start < values.Length); m_start++) {
                    var start = m_start;

                    if (rows == 16) {
                        if (budget.Spent) { return false; }
                        rows = 0;
                    }
                    if (((start / stride) % n) != 0) { m_start += (((n - 1) * stride) - 1); continue; }
                    rows++;
                    for (var i = 1; ((i + 2) < n); i++) {
                        var (before, value, after, further) = (values[(start + ((i - 1) * stride))], values[(start + (i * stride))], values[(start + ((i + 1) * stride))], values[(start + ((i + 2) * stride))]);
                        var inside = (value < 0f);

                        if (((before < 0f) != inside) || ((after < 0f) != inside) || ((further < 0f) != inside)) { continue; }
                        if ((MathF.Abs(x: value) <= NearAt(sample: (start + (i * stride)))) || (MathF.Abs(x: after) <= NearAt(sample: (start + ((i + 1) * stride))))) { continue; }

                        var slope = (MathF.Max(x: MathF.Abs(x: (value - before)), y: MathF.Max(x: MathF.Abs(x: (after - value)), y: MathF.Abs(x: (further - after)))) / h);

                        if (!PassesBetween(after: MathF.Abs(x: after), before: MathF.Abs(x: before), further: MathF.Abs(x: further), reach: (h * slope), tolerance: 0f, value: MathF.Abs(x: value))) { continue; }

                        // The field at a pair a sheet lies between falls toward the sheet along the line and changes little
                        // across it; a pair that lies beside a solid (a line a step over a plate's top reads the plate's two
                        // ends as falls either side of a flat floor) changes across the line by the step instead.
                        var (first, second) = ((start + (i * stride)), (start + ((i + 1) * stride)));

                        if (ChangesAcross(axis: axis, sample: first, slope: slope, values: values) || ChangesAcross(axis: axis, sample: second, slope: slope, values: values)) { continue; }
                        between[first] |= ((byte)(1 << axis));
                        between[second] |= ((byte)(1 << axis));
                    }
                }
            }

            return true;

            // Whether the field changes between a sample and a neighbour along an axis other than `axis` by more than
            // AcrossChange of that step at the line's own slope, either way: a sheet between the pair changes the field
            // across the line by its tilt alone, while a solid beside the line draws the field down toward it on one side
            // and lets it rise on the other.
            bool ChangesAcross(ReadOnlySpan<float> values, int axis, int sample, float slope) {
                var magnitude = MathF.Abs(x: values[sample]);

                for (var across = 0; (across < 3); across++) {
                    if (across == axis) { continue; }

                    var (strideAcross, countAcross, spacingAcross) = (m_strides[across], m_counts[across], m_spacing[across]);
                    var at = ((sample / strideAcross) % countAcross);
                    var limit = ((AcrossChange * spacingAcross) * slope);

                    if (((at > 0) && (MathF.Abs(x: (magnitude - MathF.Abs(x: values[(sample - strideAcross)]))) > limit)) ||
                        (((at + 1) < countAcross) && (MathF.Abs(x: (magnitude - MathF.Abs(x: values[(sample + strideAcross)]))) > limit))) {
                        return true;
                    }
                }

                return false;
            }
            // The magnitude within which a sample is kept on its own: its block's admission reach, or `near`.
            float NearAt(int sample) => ((nearAt is null)
                ? near
                : nearAt.At(x: (sample % dims.X), y: ((sample / dims.X) % dims.Y), z: (sample / (dims.X * dims.Y))));
        }
    }

    /// <summary>Returns whether a sheet or gap thinner than the spacing passes between any two samples of a band's lattice:
    /// the test of <see cref="SheetsBetween"/> on pairs within the band. A skipped block excludes every incident edge
    /// even where overlapping bounds give its stored samples different fills.</summary>
    /// <param name="samples">The lattice's samples.</param>
    /// <param name="cell">The spacing along each axis, in world units.</param>
    /// <returns>Whether a sheet passes between some pair.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="samples"/> is <see langword="null"/>.</exception>
    public static bool AnySheetBetween(SdfLatticeSamples samples, Vector3 cell) {
        var any = false;

        foreach (var _ in ScanSheets(samples: samples, cell: cell, complete: result => any = result)) { }
        return any;
    }
    public static SdfLatticeSteps BeginSheetSearch(SdfLatticeSamples samples, Vector3 cell, Action<bool> complete) =>
        new(ScanSheets(cell: cell, complete: complete, samples: samples));

    private static IEnumerable<bool> ScanSheets(SdfLatticeSamples samples, Vector3 cell, Action<bool> complete) {
        ArgumentNullException.ThrowIfNull(argument: samples);

        var band = samples.Band;
        int[] counts = [band.Samples.X, band.Samples.Y, band.Samples.Z];
        float[] spacing = [cell.X, cell.Y, cell.Z];
        var at = new int[3];
        var rows = 0;
        var line = new float[Math.Max(val1: counts[0], val2: Math.Max(val1: counts[1], val2: counts[2]))];

        for (var axis = 0; (axis < 3); axis++) {
            var (n, h) = (counts[axis], spacing[axis]);
            var (u, v) = (((axis + 1) % 3), ((axis + 2) % 3));

            if (n < 4) { continue; }
            for (var k = 0; (k < counts[v]); k++) {
                for (var j = 0; (j < counts[u]); j++) {
                    if ((++rows & 15) == 0) { yield return false; }
                    at[u] = j;
                    at[v] = k;
                    // A line no stored block crosses holds no pair.
                    if (!samples.TryReadLine(axis: axis, values: line, x: at[0], y: at[1], z: at[2])) { continue; }
                    for (var i = 1; ((i + 2) < n); i++) {
                        at[axis] = i;
                        if (band.SkippedAt(x: at[0], y: at[1], z: at[2])) {
                            i |= (SdfLatticeBand.Edge - 1);
                            continue;
                        }
                        at[axis] = (i + 1);
                        if (band.SkippedAt(x: at[0], y: at[1], z: at[2])) { continue; }

                        var (before, value, after, further) = (line[(i - 1)], line[i], line[(i + 1)], line[(i + 2)]);
                        var inside = (value < 0f);

                        if (((before < 0f) != inside) || ((after < 0f) != inside) || ((further < 0f) != inside)) { continue; }
                        if ((MathF.Abs(x: value) <= 0f) || (MathF.Abs(x: after) <= 0f)) { continue; }

                        var slope = (MathF.Max(x: MathF.Abs(x: (value - before)), y: MathF.Max(x: MathF.Abs(x: (after - value)), y: MathF.Abs(x: (further - after)))) / h);

                        if (!PassesBetween(after: MathF.Abs(x: after), before: MathF.Abs(x: before), further: MathF.Abs(x: further), reach: (h * slope), tolerance: 0f, value: MathF.Abs(x: value))) { continue; }
                        at[axis] = i;
                        if (ChangesAcross(at: at, slope: slope, value: value)) { continue; }
                        at[axis] = (i + 1);
                        if (ChangesAcross(at: at, slope: slope, value: after)) { continue; }
                        complete(true);
                        yield break;
                    }
                }
            }

            // Whether the field changes between the sample at `at` and a neighbour across `axis` by more than AcrossChange
            // of that step at the line's own slope, as SheetsBetween's test reads it.
            bool ChangesAcross(Span<int> at, float slope, float value) {
                var magnitude = MathF.Abs(x: value);

                for (var across = 0; (across < 3); across++) {
                    if (across == axis) { continue; }

                    var limit = ((AcrossChange * spacing[across]) * slope);
                    var place = at[across];

                    foreach (var step in ((ReadOnlySpan<int>)[-1, 1])) {
                        if (((place + step) < 0) || ((place + step) >= counts[across])) { continue; }
                        at[across] = (place + step);

                        var beside = samples.Value(x: at[0], y: at[1], z: at[2]);

                        at[across] = place;
                        if (MathF.Abs(x: (magnitude - MathF.Abs(x: beside))) > limit) { return true; }
                    }
                }
                return false;
            }
        }
        complete(false);
    }
    // A slowly widening sheet can pass between two outside rows on one line and
    // contain both on the next. Interpolating the first line would cap the sheet
    // at the common face. The inward slopes must predict more depth than either
    // row gains across the line, excluding a line grazing a solid's corner.
    private bool JoinsSheet(ReadOnlySpan<int> at, int axis, float before, float value, float after, float further) {
        if (value < 0f) { return false; }
        var depth = (0.5f * ((MathF.Min(x: (before - value), y: (further - after)) - value) - after));

        if (!(depth > MathF.Max(x: value, y: after))) { return false; }

        Span<int> p = stackalloc int[3];

        for (var across = 0; (across < 3); across++) {
            if (across == axis) { continue; }
            var count = ((across == 0) ? m_samplesX : ((across == 1) ? m_samplesY : m_samplesZ));

            for (var direction = -1; (direction <= 1); direction += 2) {
                at.CopyTo(destination: p);
                p[across] += direction;
                if (((uint)p[across]) >= ((uint)count)) { continue; }
                var low = ValueAt(x: p[0], y: p[1], z: p[2]);

                if (!((low < 0f) && ((value - low) < depth))) { continue; }
                p[axis]++;
                var high = ValueAt(x: p[0], y: p[1], z: p[2]);

                if (!((high < 0f) && ((after - high) < depth))) { continue; }
                p[axis]++;
                if (ValueAt(x: p[0], y: p[1], z: p[2]) < 0f) { continue; }
                p[axis] -= 3;
                if (ValueAt(x: p[0], y: p[1], z: p[2]) >= 0f) { return true; }
            }
        }
        return false;
    }
    // Two positive samples rebound before the next solid. Require the inward
    // slope to put the sheet deeper than both sample distances, as at a taper.
    private static bool BehindRim(float before, float value, float after, float further) {
        if ((value < 0f) || (after < 0f) || ((before < 0f) == (further < 0f))) { return false; }
        var near = ((before < 0f) ? after : value);
        var rebound = ((before < 0f) ? value : after);
        var fall = (MathF.Max(x: before, y: further) - near);

        return ((rebound > near) && ((0.5f * ((fall - near) - rebound)) > rebound));
    }
    // A second sheet can flatten one approach to a thin first sheet. When the other side falls
    // steeply enough to span both outside distances, measure the pair if adjacent lines agree.
    // Only an actual fine sample or the stricter two-sided closure test may change a sign.
    private static bool MeasureBetween(float before, float value, float after, float further, float reach, float tolerance) {
        if ((value >= 0f) && (before > value) && (further > after)) {
            var steep = MathF.Max(x: (before - value), y: (further - after));

            if ((steep > (0.5f * reach)) && ((value + after) < steep)) { return true; }
        }
        return PassesBetween(before: MathF.Abs(x: before), value: MathF.Abs(x: value), after: MathF.Abs(x: after), further: MathF.Abs(x: further), reach: reach, tolerance: tolerance);
    }
    // Whether a sheet passed between two samples of one sign, `value` and `after`, whose neighbours `before` and `further`
    // lie a step out on either side, all as magnitudes: the field falls toward the pair from both sides by over half
    // `reach`, the most it changes over a step there, and the falls, extended, meet within `tolerance` of `reach` of the
    // surface. `reach` carries the field's own scale, since a field that is no true distance (a scope, a flare, a
    // non-uniform scale) changes by less, or more, than a step's length over a step. The refinement's tolerance of a
    // tenth admits a solid's edge or corner a line grazes, whose falls meet at or above the surface, and tells it apart
    // by the lines beside (Thickens, ThinBeside); a test with no lines to compare passes no tolerance, since a sheet's
    // falls meet below the surface by half its thickness and a grazed edge's never do. A gap between two inside samples
    // takes a negative tolerance, half a fine cell (Refine): solids that touch meet at the surface and are no gap.
    private static bool PassesBetween(float before, float value, float after, float further, float reach, float tolerance) {
        var fallA = (before - value);
        var fallB = (further - after);

        if (!(reach > 0f) || (fallA <= (0.5f * reach)) || (fallB <= (0.5f * reach))) {
            return false;
        }

        var t = Math.Clamp(max: 1f, min: 0f, value: (((value - after) + fallB) / (fallA + fallB)));

        return ((value - (fallA * t)) < (tolerance * reach));
    }

    /// <summary>Returns the spacing a surface turning at <paramref name="radius"/> contours smooth at: its radius over
    /// <see cref="CellsPerRadius"/> cells, so each cell turns under the contour's crease split
    /// (<see cref="SdfContour.SplitAtCreases"/>) and the surface shades round rather than as flat facets, or the cell whose
    /// chord strays inside it by no more than <see cref="SilhouetteError"/> (a radius r contoured at cell c strays by about
    /// c² / 8r), whichever is finer.</summary>
    /// <param name="radius">The surface's radius of curvature, in world units.</param>
    /// <returns>The spacing, in world units; zero for a radius that is not positive.</returns>
    public static float RoundCell(float radius) =>
        ((radius > 0f) ? MathF.Min(x: (radius / CellsPerRadius), y: MathF.Sqrt(x: ((8f * radius) * SilhouetteError))) : 0f);

    /// <summary>The cells a round surface's radius spans at most where it contours smooth (<see cref="RoundCell"/>): each
    /// cell then turns about 19 degrees, under the contour's 25-degree crease split.</summary>
    public const float CellsPerRadius = 3f;
    /// <summary>The farthest, in world units, a contour's chord strays inside a round surface where it contours smooth
    /// (<see cref="RoundCell"/>): a fifth of a millimetre, about half a pixel at the closest a camera comes to a body,
    /// about 0.4 m.</summary>
    public const float SilhouetteError = 2.0e-4f;

    // A sheet can continue into a neighbour across a face or edge. A corner alone shares only a coarse sample.
    private bool TouchesThin(int cell) {
        var (x, y, z) = m_band.CellOf(index: cell);
        foreach (var (i, j, k) in CellsAround(cell: cell)) {
            if (((i == x) || (j == y) || (k == z)) && (m_thin[CellIndex(x: i, y: j, z: k)] != 0)) { return true; }
        }
        return false;
    }
    // Use each axis's step to estimate how much the surface turns within the cell. A turn anywhere sets the region's
    // split. A flat stencil on another axis cannot rule out a crease between its samples.
    private int CurvedSplit(int x, int y, int z, int cell, float nearest, bool hasThin) {
        var bend = Vector3.Zero;
        var edgeBend = Vector3.Zero;
        var fieldBend = Vector3.Zero;
        byte signs = 0;
        // Stencils in the short axis's surface band track the zero surface. Farther out, a plate's field bends
        // around its edge even though the plate faces themselves are flat.
        var halfCell = (0.5f * m_cell);
        var surfaceBand = VectorFunctions.MinComponent(value: halfCell);

        for (var corner = 0; (corner < 8); corner++) {
            var (sx, sy, sz) = ((x + (corner & 1)), (y + ((corner >> 1) & 1)), (z + ((corner >> 2) & 1)));
            var value = ValueAt(x: sx, y: sy, z: sz);

            var (dx, bx, crossX) = Stencil(value: value, low: ValueAt(x: Math.Max(val1: (sx - 1), val2: 0), y: sy, z: sz), high: ValueAt(x: Math.Min(val1: (sx + 1), val2: (m_samplesX - 1)), y: sy, z: sz), coordinate: sx, samples: m_samplesX, forward: (sx == x));
            var (dy, by, crossY) = Stencil(value: value, low: ValueAt(x: sx, y: Math.Max(val1: (sy - 1), val2: 0), z: sz), high: ValueAt(x: sx, y: Math.Min(val1: (sy + 1), val2: (m_samplesY - 1)), z: sz), coordinate: sy, samples: m_samplesY, forward: (sy == y));
            var (dz, bz, crossZ) = Stencil(value: value, low: ValueAt(x: sx, y: sy, z: Math.Max(val1: (sz - 1), val2: 0)), high: ValueAt(x: sx, y: sy, z: Math.Min(val1: (sz + 1), val2: (m_samplesZ - 1))), coordinate: sz, samples: m_samplesZ, forward: (sz == z));
            // Compare all eight stencils in field units, including corners outside the spatial surface band.
            // The split itself still uses the local slope to convert the turning radius to world units.
            signs |= NearSign(value: value);
            var second = new Vector3(x: bx, y: by, z: bz);

            if (!float.IsFinite(f: ((bx + by) + bz))) { return 64; }
            fieldBend = Vector3.Max(value1: fieldBend, value2: second);
            // Scopes scale a displaced field for tracing. Curvature and the surface band need spatial units even
            // when the field is scaled, and a nearly stationary sample with bends needs the finest requested split.
            var slope = (new Vector3(x: dx, y: dy, z: dz) / m_cell).Length();
            var magnitude = MathF.Abs(x: value);

            if (magnitude > (surfaceBand * slope)) {
                // A thin sheet can end between two outside rows. At that turn the centred
                // derivative cancels, even though an approach from either side reaches the
                // sheet. Read the steeper one-sided slope only beside an actual thin cell.
                if (hasThin && (value > 0f)) {
                    var approach = MathF.Max(x: Approach(bend: bx, slope: dx, step: m_cell.X), y: MathF.Max(x: Approach(bend: by, slope: dy, step: m_cell.Y), y: Approach(bend: bz, slope: dz, step: m_cell.Z)));

                    if ((value <= (surfaceBand * approach)) && TouchesThin(cell: cell)) {
                        bend = Vector3.Max(value1: bend, value2: (second / approach));
                        continue;
                    }
                }
                if (slope > 0f) {
                    // Both ends of a longer edge can lie outside the short axis's band. When the edge brackets a
                    // crossing and its stencil bends, measure a midpoint so the contour can follow the face.
                    var edge = new Vector3(
                        x: ((crossX && (magnitude <= (halfCell.X * slope))) ? bx : 0f),
                        y: ((crossY && (magnitude <= (halfCell.Y * slope))) ? by : 0f),
                        z: ((crossZ && (magnitude <= (halfCell.Z * slope))) ? bz : 0f)
                    );

                    edgeBend = Vector3.Max(value1: edgeBend, value2: (edge / slope));
                }
                continue;
            }
            if (slope > 0f) { bend = Vector3.Max(value1: bend, value2: (second / slope)); } else if (second != Vector3.Zero) { return 64; }
        }

        if ((bend == Vector3.Zero) && (edgeBend == Vector3.Zero)) { return 1; }
        if (!MayCross(bendX: fieldBend.X, bendY: fieldBend.Y, bendZ: fieldBend.Z, nearest: nearest, signs: signs) &&
            !(hasThin && TouchesThin(cell: cell))) { return 1; }
        return Math.Max(val1: Split(second: bend), val2: Math.Min(val1: 2, val2: Split(second: edgeBend)));

        static float Approach(float slope, float bend, float step) =>
            ((MathF.Abs(x: slope) <= (0.5f * bend)) ? ((MathF.Abs(x: slope) + (0.5f * bend)) / step) : 0f);

        int Split(Vector3 second) =>
            Math.Max(val1: Needed(bend: second.X, step: m_cell.X), val2: Math.Max(val1: Needed(bend: second.Y, step: m_cell.Y), val2: Needed(bend: second.Z, step: m_cell.Z)));

        static int Needed(float step, float bend) => ((bend > 0f)
            ? (int)MathF.Min(x: 64f, y: MathF.Ceiling(x: (step / RoundCell(radius: ((step * step) / bend))))) : 1);

        static (float Slope, float Bend, bool Crosses) Stencil(float value, float low, float high, int coordinate, int samples, bool forward) {
            var (before, after) = ((value - low), (high - value));
            var crosses = (((forward ? high : low) < 0f) != (value < 0f));

            return (((coordinate > 0) && ((coordinate + 1) < samples))
                ? (((after + before) * 0.5f), MathF.Abs(x: (after - before)), crosses)
                : ((after + before), 0f, crosses));
        }
    }
    // The most the field changes per world unit between a coarse sample and any of its six neighbours: the scale of the
    // field there, which a step's change is measured against (PassesBetween).
    private float Slope(int x, int y, int z) {
        var value = ValueAt(x: x, y: y, z: z);
        var slope = 0f;

        if (x > 0) { slope = MathF.Max(x: slope, y: (MathF.Abs(x: (value - ValueAt(x: (x - 1), y: y, z: z))) / m_cell.X)); }
        if ((x + 1) < m_samplesX) { slope = MathF.Max(x: slope, y: (MathF.Abs(x: (value - ValueAt(x: (x + 1), y: y, z: z))) / m_cell.X)); }
        if (y > 0) { slope = MathF.Max(x: slope, y: (MathF.Abs(x: (value - ValueAt(x: x, y: (y - 1), z: z))) / m_cell.Y)); }
        if ((y + 1) < m_samplesY) { slope = MathF.Max(x: slope, y: (MathF.Abs(x: (value - ValueAt(x: x, y: (y + 1), z: z))) / m_cell.Y)); }
        if (z > 0) { slope = MathF.Max(x: slope, y: (MathF.Abs(x: (value - ValueAt(x: x, y: y, z: (z - 1)))) / m_cell.Z)); }
        if ((z + 1) < m_samplesZ) { slope = MathF.Max(x: slope, y: (MathF.Abs(x: (value - ValueAt(x: x, y: y, z: (z + 1)))) / m_cell.Z)); }

        return slope;
    }

    /// <summary>Returns the field's typical change per world unit across its surface: the median, over the coarse lattice
    /// edges that change sign, of the change along the edge over its length. A field that is no true distance changes by
    /// less, or more, than one.</summary>
    /// <returns>The median slope, in field units per world unit; one where no edge changes sign.</returns>
    public float SurfaceSlope() {
        foreach (var _ in BandSurfaceSlope()) { }
        return m_surfaceSlope!.Value;
    }
    public SdfLatticeSteps BeginSurfaceSlope() => new(BandSurfaceSlope());

    private float? m_surfaceSlope;

    // SurfaceSlope over the band: a sign-changing edge lies in a cell holding a zero, whose corners all lie in blocks not
    // skipped (SdfLatticeBand), so only the samples of those blocks start one. The median reads the edges' slopes as a
    // multiset, so the order they are met in does not change it.
    private IEnumerable<bool> BandSurfaceSlope() {
        if (m_surfaceSlope.HasValue) { yield break; }
        using var slopes = new OwnedBuffer<float>(allocator: m_allocator, observer: m_observer);

        var (blocksX, blocksY, blocksZ) = m_band.Blocks;

        for (var bz = 0; (bz < blocksZ); bz++) {
            for (var by = 0; (by < blocksY); by++) {
                for (var bx = 0; (bx < blocksX); bx++) {
                    if ((bx & 15) == 15) { yield return false; }
                    if (m_band.Skipped(block: m_band.Block(bx: bx, by: by, bz: bz))) { continue; }
                    yield return false;
                    for (var z = (bz * SdfLatticeBand.Edge); (z < Math.Min(val1: m_samplesZ, val2: ((bz + 1) * SdfLatticeBand.Edge))); z++) {
                        for (var y = (by * SdfLatticeBand.Edge); (y < Math.Min(val1: m_samplesY, val2: ((by + 1) * SdfLatticeBand.Edge))); y++) {
                            for (var x = (bx * SdfLatticeBand.Edge); (x < Math.Min(val1: m_samplesX, val2: ((bx + 1) * SdfLatticeBand.Edge))); x++) {
                                var value = ValueAt(x: x, y: y, z: z);

                                if ((x + 1) < m_samplesX) { Edge(value: value, next: ValueAt(x: (x + 1), y: y, z: z), length: m_cell.X); }
                                if ((y + 1) < m_samplesY) { Edge(value: value, next: ValueAt(x: x, y: (y + 1), z: z), length: m_cell.Y); }
                                if ((z + 1) < m_samplesZ) { Edge(value: value, next: ValueAt(x: x, y: y, z: (z + 1)), length: m_cell.Z); }
                            }
                        }
                    }
                }
            }
        }

        foreach (var _ in SdfDualContouring.Sort(allocator: m_allocator, observer: m_observer, values: slopes)) { yield return false; }
        var middle = (slopes.Length / 2);

        m_surfaceSlope = ((slopes.Length == 0) ? 1f : (((slopes.Length & 1) != 0) ? slopes[middle]
            : (slopes[(middle - 1)] + ((slopes[middle] - slopes[(middle - 1)]) * 0.5f))));

        void Edge(float value, float next, float length) {
            if ((value < 0f) != (next < 0f)) { slopes.Add(item: (MathF.Abs(x: (value - next)) / length)); }
        }
    }

    /// <summary>Measures a coarse rung's outward field offset before its samples are shifted.
    /// Keep the original surface where the interior spans all three axes and each
    /// component reached by a half-diagonal shift already has an interior.</summary>
    public SdfLatticeSteps BeginFloorOffset() => new(ChooseFloorOffset());

    /// <summary>Gets the field offset after <see cref="BeginFloorOffset"/> completes.</summary>
    public float FloorOffset { get; private set; }

    private bool HasLowerFace(int x, int y, int z, float level) =>
        (((x > 0) && (ValueAt(x: (x - 1), y: y, z: z) < level)) ||
        (((x + 1) < m_samplesX) && (ValueAt(x: (x + 1), y: y, z: z) < level)) ||
        ((y > 0) && (ValueAt(x: x, y: (y - 1), z: z) < level)) ||
        (((y + 1) < m_samplesY) && (ValueAt(x: x, y: (y + 1), z: z) < level)) ||
        ((z > 0) && (ValueAt(x: x, y: y, z: (z - 1)) < level)) ||
        (((z + 1) < m_samplesZ) && (ValueAt(x: x, y: y, z: (z + 1)) < level)));
    // A fold can put a local minimum on the same shell as a measured
    // interior. Look for a lower sample without stepping outside that shell.
    // Exhausting the bounded search conservatively keeps the offset.
    private bool ReachesLower(int x, int y, int z, float value, float shell) {
        if (HasLowerFace(level: value, x: x, y: y, z: z)) { return true; }

        Span<(int X, int Y, int Z)> pending = stackalloc (int, int, int)[128];

        pending[0] = (x, y, z);
        var count = 1;

        for (var i = 0; (i < count); i++) {
            var p = pending[i];

            for (var face = 0; (face < 6); face++) {
                var step = (((face & 1) == 0) ? -1 : 1);
                var nx = (p.X + ((face < 2) ? step : 0));
                var ny = (p.Y + ((face is 2 or 3) ? step : 0));
                var nz = (p.Z + ((face >= 4) ? step : 0));

                if ((((uint)nx) >= ((uint)m_samplesX)) || (((uint)ny) >= ((uint)m_samplesY)) || (((uint)nz) >= ((uint)m_samplesZ))) { continue; }
                var near = ValueAt(x: nx, y: ny, z: nz);

                if (near < value) { return true; }
                if ((near >= shell) || pending[..count].Contains(value: (nx, ny, nz))) { continue; }
                if (count == pending.Length) { return false; }
                pending[count++] = (nx, ny, nz);
            }
        }
        return false;
    }
    private IEnumerable<bool> ChooseFloorOffset() {
        foreach (var _ in BandSurfaceSlope()) { yield return false; }
        var reach = (0.5f * m_cell.Length());
        var full = (reach * SurfaceSlope());
        var half = (0.5f * full);
        var supported = true;
        var descends = true;
        var alongX = false;
        var alongY = false;
        var alongZ = false;
        var nearest = float.PositiveInfinity;
        var exterior = float.PositiveInfinity;
        (int X, int Y, int Z) at = default;

        var (nx, ny, nz) = m_band.Blocks;
        const int Edge = SdfLatticeBand.Edge;

        for (var bz = 0; (bz < nz); bz++) {
            for (var by = 0; (by < ny); by++) {
                for (var bx = 0; (bx < nx); bx++) {
                    var block = m_band.Block(bx: bx, by: by, bz: bz);

                    if ((block & 15) == 15) { yield return false; }
                    if (m_band.Skipped(block: block)) { continue; }
                    for (var z = (bz * Edge); (z < Math.Min(val1: m_samplesZ, val2: ((bz + 1) * Edge))); z++) {
                        for (var y = (by * Edge); (y < Math.Min(val1: m_samplesY, val2: ((by + 1) * Edge))); y++) {
                            for (var x = (bx * Edge); (x < Math.Min(val1: m_samplesX, val2: ((bx + 1) * Edge))); x++) {
                                var value = ValueAt(x: x, y: y, z: z);

                                if (value < nearest) {
                                    nearest = value;
                                    at = (x, y, z);
                                }
                                if ((x == 0) || (y == 0) || (z == 0) || ((x + 1) == m_samplesX) || ((y + 1) == m_samplesY) || ((z + 1) == m_samplesZ)) {
                                    exterior = MathF.Min(x: exterior, y: value);
                                }
                                if (value < 0f) {
                                    if (!alongX && (x > 0) && (ValueAt(x: (x - 1), y: y, z: z) < 0f)) { alongX = true; }
                                    if (!alongY && (y > 0) && (ValueAt(x: x, y: (y - 1), z: z) < 0f)) { alongY = true; }
                                    if (!alongZ && (z > 0) && (ValueAt(x: x, y: y, z: (z - 1)) < 0f)) { alongZ = true; }
                                    continue;
                                }
                                if (value >= full) { continue; }
                                if (supported && (value >= half)) {
                                    if (HasLowerFace(level: half, x: x, y: y, z: z)) { continue; }
                                    supported = false;
                                }
                                // Following strictly lower samples in a face-connected component
                                // must reach the original interior, or stop at a minimum. Even a
                                // single nonnegative minimum can mark a detached subcell component.
                                if (descends && !ReachesLower(shell: full, value: value, x: x, y: y, z: z)) { descends = false; }
                            }
                        }
                    }
                }
            }
        }
        if (descends && alongX && alongY && alongZ) {
            FloorOffset = 0f;
            yield break;
        }
        var offset = (((nearest < 0f) && supported) ? half : full);
        // Without a crossing SurfaceSlope has no evidence for the field's gain. Read it near
        // the first possible component. A fold can scale metres down by an order of magnitude.
        if ((nearest >= 0f) && (nearest < full)) {
            var local = (reach * Slope(x: at.X, y: at.Y, z: at.Z));

            if (local > nearest) { offset = MathF.Min(x: offset, y: local); }
        }
        // Keep an exterior ring. If there is no open interval admitting even the closest
        // sample without swallowing the boundary, leave the unshifted field for recovery.
        if (offset >= exterior) {
            var entry = MathF.Max(x: 0f, y: nearest);

            offset = ((exterior > entry) ? (entry + (0.5f * (exterior - entry))) : 0f);
        }
        FloorOffset = offset;
    }

    /// <summary>Measures a coarse field before a caller applies its contour offset.</summary>
    public static float SurfaceSlope(ReadOnlySpan<float> values, int samplesX, int samplesY, int samplesZ, Vector3 cell) {
        int Index(int x, int y, int z) => BoxCells3.Flatten(height: samplesY, width: samplesX, x: x, y: y, z: z);
        var slopes = new List<float>();

        for (var z = 0; (z < samplesZ); z++) {
            for (var y = 0; (y < samplesY); y++) {
                for (var x = 0; (x < samplesX); x++) {
                    var value = values[Index(x: x, y: y, z: z)];

                    if (((x + 1) < samplesX) && ((value < 0f) != (values[Index(x: (x + 1), y: y, z: z)] < 0f))) { slopes.Add(item: (MathF.Abs(x: (value - values[Index(x: (x + 1), y: y, z: z)])) / cell.X)); }
                    if (((y + 1) < samplesY) && ((value < 0f) != (values[Index(x: x, y: (y + 1), z: z)] < 0f))) { slopes.Add(item: (MathF.Abs(x: (value - values[Index(x: x, y: (y + 1), z: z)])) / cell.Y)); }
                    if (((z + 1) < samplesZ) && ((value < 0f) != (values[Index(x: x, y: y, z: (z + 1))] < 0f))) { slopes.Add(item: (MathF.Abs(x: (value - values[Index(x: x, y: y, z: (z + 1))])) / cell.Z)); }
                }
            }
        }

        return ((slopes.Count > 0) ? OrderStatistics.SelectMedian(samples: CollectionsMarshal.AsSpan(list: slopes)) : 1f);
    }
    /// <summary>Answers a run of the fine samples the last round named: <see cref="Refine"/>'s, <see cref="RefinePlanned"/>'s
    /// or <see cref="RefineNear"/>'s.</summary>
    /// <param name="first">The first sample the run answers, in that round's order.</param>
    /// <param name="values">The run's field values.</param>
    /// <param name="materials">The run's materials, one per value.</param>
    /// <param name="iso">The field value sought by the contour, in the units of the samples.</param>
    /// <exception cref="ArgumentException">The run's arrays differ in length or reach past the round's fine
    /// samples.</exception>
    public void AnswerRefinement(int first, ReadOnlySpan<float> values, ReadOnlySpan<int> materials, float iso = 0f) {
        if ((values.Length != materials.Length) || (first < 0) || (first > (RefinedPoints.Length - values.Length))) {
            throw new ArgumentException(message: "A refinement answer holds one value and material per fine sample it names.");
        }

        var start = (m_roundStart + first);

        for (var index = 0; (index < values.Length); index++) {
            var slot = (Certificate.Enabled ? m_roundSlots[(first + index)] : (start + index));

            m_fineValues[slot] = (values[index] - iso);
            m_fineMaterials[slot] = materials[index];
        }
        m_signKnown.Resize(0);
        m_signInside.Resize(0);
    }

    // Closing sheets changes their edge crossings deliberately; the surface rows' searches and gradients read the
    // resulting lattice, prepared once after the refinement answers arrive. A lattice whose two-round cells still wait for
    // their second round (RefineNear) has sub-cells no choice has measured or released, so it prepares nothing.
    // On the walk through the mixed sign blocks each visited corner caches its sign on first use.
    private IEnumerable<bool> PrepareCrossingsSteps() {
        if (m_nearPending) { throw new InvalidOperationException(message: "The lattice's second round of fine samples is still to choose (RefineNear)."); }
        if (m_crossingsPrepared) { yield break; }
        m_roundSlots.Free();
        m_contourPhase = "size-signs";
        SizeSigns();
        yield return false;
        m_contourPhase = "mark-cells";
        foreach (var _ in MarkCellsSteps()) { yield return false; }
        yield return false;
        m_contourPhase = "close-sheets";
        foreach (var _ in CloseSheetsSteps()) { yield return false; }
        yield return false;
        m_contourPhase = "sign-blocks";
        foreach (var _ in MarkSignBlocksSteps()) { yield return false; }
        yield return false;
        m_contourPhase = "crossing-edges";
        foreach (var _ in CrossingEdgesSteps()) { yield return false; }
        m_crossingsPrepared = true;
    }

    // The planes of m_cellMarks.
    private const int CrossedPlane = 0;
    private const int RefinedPlane = 1;
    private const int MixedPlane = 2;
    // A value below zero by less than this may vanish from an interpolation's sum: its product with the largest weight
    // of a stride or coarse cell's corners, at least an eighth, still lies above the least normal float.
    private const float SureInside = -1.0e-37f;

    private int CellPlaneWords => ((m_cellRowWords * (m_samplesY - 1)) * (m_samplesZ - 1));

    private Span<ulong> CellPlane(int plane) => m_cellMarks.GetSpan().Slice(length: CellPlaneWords, start: (plane * CellPlaneWords));
    // Marks the cells (m_cellMarks) CrossingEdges, ListGradientSamples and MarkSignBlocks read, so each walks the cells
    // the surface touches rather than the whole lattice: the cells whose corners change sign, a word of cells at a time,
    // and of the refined cells those whose fine samples may. A fine sample's value is a measured one or a sum, by weights
    // of one sign summing to one, of measured values in its cell's closed box: its coarse corners and the measured samples
    // in or on it (a sample on a face, edge or corner sums only samples there, whatever cell holds it). Such a sum of
    // values all below SureInside is below zero, and of values none below zero is not, so a refined cell whose values are
    // all one or all the other holds no fine crossing. A value that is not finite spoils a sum even at a weight of zero
    // (CoarseValue), so a lattice holding one marks every refined cell.
    //
    // As steps: a resume point every MarkRowsPerStep rows of coarse samples or of cells, and every CrossingWorkPerStep
    // measured fine samples.
    private IEnumerable<bool> MarkCellsSteps() {
        var cellsX = (m_samplesX - 1);
        var cellsY = (m_samplesY - 1);
        var cellsZ = (m_samplesZ - 1);
        var rowWords = BitWords.WordsFor(members: cellsX);
        var planeWords = ((rowWords * cellsY) * cellsZ);
        var sampleWords = BitWords.WordsFor(members: m_samplesX);
        var sampleRows = (m_samplesY * m_samplesZ);
        var refines = (m_factors != SdfLatticeAxes.One);

        m_cellRowWords = rowWords;
        m_cellMarks.Resize(clear: true, length: (3 * planeWords), preserve: false);

        // Per row of coarse samples along X, a run of words: which lie inside, and which by less than SureInside. Per
        // cell, row by row as m_cellMarks: whether a measured fine sample its fine samples read lies inside, and whether
        // one does not; a doubtful one (inside by less than SureInside) both.
        using var scratch = OwnedBuffer<ulong>.OfLength(allocator: m_allocator, clear: true, length: (((2 * sampleRows) * sampleWords) + (2 * planeWords)), observer: m_observer);
        var finite = true;

        for (var row = 0; (row < sampleRows); row++) {
            finite &= MarkSampleRow(row: row, sampleRows: sampleRows, sampleWords: sampleWords, work: scratch.GetSpan());
            if (((row + 1) % MarkRowsPerStep) == 0) { yield return false; }
        }
        if (refines) {
            for (var slot = 0; (finite && (slot < m_fineValues.Length)); slot++) {
                finite = MarkMeasuredHolders(planeWords: planeWords, sampleRows: sampleRows, sampleWords: sampleWords, slot: slot, work: scratch.GetSpan());
                if (((slot + 1) % CrossingWorkPerStep) == 0) { yield return false; }
            }
        }
        for (var row = 0; (row < (cellsY * cellsZ)); row++) {
            MarkCellRow(finite: finite, planeWords: planeWords, row: row, sampleRows: sampleRows, sampleWords: sampleWords, work: scratch.GetSpan());
            if (((row + 1) % MarkRowsPerStep) == 0) { yield return false; }
        }
        m_finiteValues = finite;
    }

    // The rows of coarse samples, or of cells, a step of MarkCellsSteps marks between resume points.
    private const int MarkRowsPerStep = 4;
    // The work a step of the crossings' phases does between resume points: fine cells walked by the crossing edges'
    // listing (a coarse cell counts one), crossing keys given their data, words of the cell planes passed, cells listed,
    // fine samples read, or surface rows listed. A few hundred microseconds.
    private const int CrossingWorkPerStep = 128;

    // Marks a row of coarse samples along X in MarkCells' scratch: which lie inside, and which doubtfully; whether every
    // value of the row is finite. A row's run of samples in one block is read through the block's one address (a block
    // that stores none reads its fill at every place).
    private bool MarkSampleRow(Span<ulong> work, int row, int sampleRows, int sampleWords) {
        var signs = work.Slice(length: sampleWords, start: (row * sampleWords));
        var doubts = work.Slice(length: sampleWords, start: ((sampleRows * sampleWords) + (row * sampleWords)));

        var (y, z) = ((row % m_samplesY), (row / m_samplesY));
        var place = SdfLatticeBand.Local(x: 0, y: y, z: z);
        var finite = true;

        for (var x = 0; (x < m_samplesX);) {
            var address = m_samples.Address(block: m_samples.BlockOf(x: x, y: y, z: z));

            for (var stop = Math.Min(val1: m_samplesX, val2: ((x | SdfLatticeBand.Mask) + 1)); (x < stop); x++) {
                var value = m_samples.ValueAtIndex(index: SdfLatticeSamples.At(address: address, local: place | (x & SdfLatticeBand.Mask)));

                finite &= float.IsFinite(f: value);
                if (value < 0f) {
                    signs[(x >> 6)] |= (1UL << (x & 63));
                    if (!(value < SureInside)) { doubts[(x >> 6)] |= (1UL << (x & 63)); }
                }
            }
        }
        return finite;
    }
    // Marks, in MarkCells' scratch, the cells whose closed box holds a measured fine sample, as one inside and as one
    // not (a doubtful one both); whether its value is finite.
    private bool MarkMeasuredHolders(Span<ulong> work, int slot, int sampleRows, int sampleWords, int planeWords) {
        var value = MeasuredValue(slot: slot);
        var key = m_fineKeys[slot];
        // The sheet walk reads this sample and its six neighbours. Publish its exact sign
        // on the first walk over the slots, before those lookups. CloseSample invalidates
        // the affected signs, including interpolated neighbours, if it changes this value.
        if (m_cacheFineSigns) {
            var word = (((int)key) >> 6);
            var bit = (1UL << (((int)key) & 63));

            if (value < 0f) { m_signInside[word] |= bit; } else { m_signInside[word] &= ~bit; }
            m_signKnown[word] |= bit;
        }
        var (x, y, z) = FineCoordinates(key: key);

        if (value < 0f) { MarkHolders(plane: work.Slice(length: planeWords, start: ((2 * sampleRows) * sampleWords)), x: x, y: y, z: z); }
        if (!(value < SureInside)) { MarkHolders(plane: work.Slice(length: planeWords, start: (((2 * sampleRows) * sampleWords) + planeWords)), x: x, y: y, z: z); }
        return float.IsFinite(f: value);
    }
    // Marks a row of cells (y + cells along y * z) in the cell planes from MarkCells' scratch.
    private void MarkCellRow(Span<ulong> work, bool finite, int row, int sampleRows, int sampleWords, int planeWords) {
        var cellsX = (m_samplesX - 1);
        var cellsY = (m_samplesY - 1);
        var rowWords = m_cellRowWords;
        var refinedCells = ((m_factors != SdfLatticeAxes.One) ? m_refined.GetSpan() : default);
        var inside = work[..(sampleRows * sampleWords)];
        var doubtful = work.Slice(length: (sampleRows * sampleWords), start: (sampleRows * sampleWords));
        var fineIn = work.Slice(length: planeWords, start: ((2 * sampleRows) * sampleWords));
        var fineOut = work.Slice(length: planeWords, start: (((2 * sampleRows) * sampleWords) + planeWords));
        var crossed = CellPlane(plane: CrossedPlane);
        var refined = CellPlane(plane: RefinedPlane);
        var mixed = CellPlane(plane: MixedPlane);
        var last = (((cellsX & 63) == 0) ? ulong.MaxValue : (cellsX & 63).LowMask<ulong>());

        var (y, z) = ((row % cellsY), (row / cellsY));
        // The cell row's four rows of corners, at (y, z), (y + 1, z), (y, z + 1) and (y + 1, z + 1).
        var (a, b, c, d) = ((y + (m_samplesY * z)), ((y + 1) + (m_samplesY * z)), (y + (m_samplesY * (z + 1))), ((y + 1) + (m_samplesY * (z + 1))));

        for (var w = 0; (w < rowWords); w++) {
            ulong Any(Span<ulong> plane, int word) => ((word < sampleWords) ? plane[((a * sampleWords) + word)] | plane[((b * sampleWords) + word)] | plane[((c * sampleWords) + word)] | plane[((d * sampleWords) + word)] : 0UL);
            ulong All(Span<ulong> plane, int word) => ((word < sampleWords) ? plane[((a * sampleWords) + word)] & plane[((b * sampleWords) + word)] & plane[((c * sampleWords) + word)] & plane[((d * sampleWords) + word)] : 0UL);

            // A cell x reads its corner columns x and x + 1: a corner inside in either, every corner inside in both, or a
            // doubtful corner in either.
            var (any, all, doubt) = (Any(plane: inside, word: w), All(plane: inside, word: w), Any(plane: doubtful, word: w));
            var anyInside = any | (any >> 1) | (Any(plane: inside, word: (w + 1)) << 63);
            var allInside = all & ((all >> 1) | (All(plane: inside, word: (w + 1)) << 63));
            var doubts = doubt | (doubt >> 1) | (Any(plane: doubtful, word: (w + 1)) << 63);
            var at = ((row * rowWords) + w);
            var cells = ((w == (rowWords - 1)) ? last : ulong.MaxValue);

            crossed[at] = (anyInside & ~allInside) & cells;
            if (refinedCells.IsEmpty) { continue; }

            var refinedWord = 0UL;

            // A cell the band keeps no state for is never refined. A word's cells run through whole blocks of cells, each
            // block's slot read once.
            for (var bit = 0; ((bit < 64) && (((w << 6) + bit) < cellsX));) {
                var first = ((w << 6) + bit);
                var slot = m_band.CellSlot(block: m_band.BlockOf(x: first, y: y, z: z));
                var stop = Math.Min(val1: (bit + SdfLatticeBand.Edge), val2: (cellsX - (w << 6)));

                if (slot < 0) {
                    bit = stop;
                    continue;
                }

                var kept = (slot << (3 * SdfLatticeBand.Shift)) | SdfLatticeBand.Local(x: 0, y: y, z: z);

                for (; (bit < stop); bit++) { refinedWord |= (refinedCells[kept | (bit & SdfLatticeBand.Mask)] ? (1UL << bit) : 0UL); }
            }
            refined[at] = refinedWord;
            mixed[at] = refinedWord & (finite ? ((((anyInside | fineIn[at]) & (~allInside | fineOut[at])) | doubts)) : ulong.MaxValue);
        }
    }
    // Sets the bit, in a plane laid out as m_cellMarks', of every coarse cell whose closed box holds the fine sample at
    // (x, y, z) (HoldersOf).
    private void MarkHolders(Span<ulong> plane, int x, int y, int z) {
        foreach (var (cx, cy, cz) in HoldersOf(x: x, y: y, z: z)) {
            plane[CellWord(x: cx, y: cy, z: cz)] |= (1UL << (cx & 63));
        }
    }
    // Whether a coarse cell whose closed box holds the fine sample at (x, y, z) lies in MarkCells' mixed plane, where values
    // of both signs may lie. Every holder of a measured sample is refined, since it touches the cell that measured it, and
    // CloseSample keeps the plane a superset as it closes samples.
    private bool HeldByMixed(int x, int y, int z, out int preceding) {
        var mixed = CellPlane(plane: MixedPlane);

        var (cx, cy, cz, lx, ly, lz) = FineCell(x: x, y: y, z: z);
        var onX = OnCellFace(at: lx, factor: m_factors.X);
        var onY = OnCellFace(at: ly, factor: m_factors.Y);
        var onZ = OnCellFace(at: lz, factor: m_factors.Z);
        // A slit is read by its first non-coarse corner. A neighbour one step
        // back on either axis therefore has to be coarse. This fine sample
        // can have at most one such neighbour.
        preceding = (((lx == 1) && onY && onZ) ? 1 : (((ly == 1) && onX && onZ) ? 4 : (((lz == 1) && onX && onY) ? 16 : 0)));
        if (!onX && !onY && !onZ) { return (((mixed[CellWord(x: cx, y: cy, z: cz)] >> (cx & 63)) & 1UL) != 0); }
        foreach (var (hx, hy, hz) in HoldersOf(cx: cx, cy: cy, cz: cz, lx: lx, ly: ly, lz: lz)) {
            if (((mixed[CellWord(x: hx, y: hy, z: hz)] >> (hx & 63)) & 1UL) != 0UL) { return true; }
        }

        return false;
    }
    // The word of a plane laid out as m_cellMarks' that holds coarse cell (x, y, z)'s bit, x & 63.
    private int CellWord(int x, int y, int z) => (((y + ((m_samplesY - 1) * z)) * m_cellRowWords) + (x >> 6));
    private BoxCells3.RangeCells CellsAround(int cell) {
        var (width, height, depth) = ((m_samplesX - 1), (m_samplesY - 1), (m_samplesZ - 1));
        var (x, y, z) = m_band.CellOf(index: cell);
        return BoxCells3.Range(
            low: (Math.Max(val1: 0, val2: (x - 1)), Math.Max(val1: 0, val2: (y - 1)), Math.Max(val1: 0, val2: (z - 1))),
            high: (Math.Min(val1: (width - 1), val2: (x + 1)), Math.Min(val1: (height - 1), val2: (y + 1)), Math.Min(val1: (depth - 1), val2: (z + 1))));
    }
    // The first and last of `count` closed spans `span` wide, laid end to end from zero, that hold place `at`, given
    // at / span as `quotient`.
    private static (int Low, int High) SpansHolding(int at, int quotient, int span, int count) =>
        (Math.Max(val1: 0, val2: (((quotient * span) == at) ? (quotient - 1) : quotient)), Math.Min(val1: quotient, val2: (count - 1)));
    // The coarse cells whose closed box holds the fine sample at (x, y, z): the cell it lies in and, along each axis it
    // lies on a face of, the cell beyond that face too.
    private BoxCells3.RangeCells HoldersOf(int x, int y, int z) {
        var (cx, cy, cz, lx, ly, lz) = FineCell(x: x, y: y, z: z);

        return HoldersOf(cx: cx, cy: cy, cz: cz, lx: lx, ly: ly, lz: lz);
    }
    // The coarse cells whose closed box holds place (lx, ly, lz) of cell (cx, cy, cz), 0 through m_factor along each axis:
    // the cell and, along each axis the place lies on a face of, the cell beyond that face within the lattice. A holder
    // (hx, hy, hz) holds the place at (lx - (hx - cx) * m_factor, ...).
    private BoxCells3.RangeCells HoldersOf(int cx, int cy, int cz, int lx, int ly, int lz) {
        var factor = m_factors;

        var (cellsX, cellsY, cellsZ) = ((m_samplesX - 1), (m_samplesY - 1), (m_samplesZ - 1));

        return BoxCells3.Range(
            high: ((((lx == factor.X) && ((cx + 1) < cellsX)) ? (cx + 1) : cx), (((ly == factor.Y) && ((cy + 1) < cellsY)) ? (cy + 1) : cy), (((lz == factor.Z) && ((cz + 1) < cellsZ)) ? (cz + 1) : cz)),
            low: ((((lx == 0) && (cx > 0)) ? (cx - 1) : cx), (((ly == 0) && (cy > 0)) ? (cy - 1) : cy), (((lz == 0) && (cz > 0)) ? (cz - 1) : cz))
        );
    }

    // The most sign blocks a refined cell splits into along each axis, so one word holds a bit for each of its blocks.
    private const int MostSignBlocks = 4;
    private const ulong SignBlockRow = ((1UL << MostSignBlocks) - 1UL);
    private const ulong SignBlockPlane = ((1UL << (MostSignBlocks * MostSignBlocks)) - 1UL);

    // A refined cell's sign blocks (MarkSignBlocks): the cell, by its index in the whole lattice (x fastest) and by the
    // band's numbering (CellIndex), its blocks along each axis, and a bit per block (SignBlockBit) set where the block's
    // closed box may hold fine samples of both signs.
    private readonly record struct SignBlocks(int Cell, int Index, SdfLatticeAxes Side, ulong Mixed);

    // The bit of a cell's sign block (x, y, z) in SignBlocks.Mixed: x fastest, MostSignBlocks places along each axis.
    private static int SignBlockBit(int x, int y, int z) => BoxCells3.Flatten(height: MostSignBlocks, width: MostSignBlocks, x: x, y: y, z: z);
    // The bits of a cell's sign blocks from low to high, inclusive, along each axis.
    private static ulong SignBlockRange(int lowX, int highX, int lowY, int highY, int lowZ, int highZ) {
        // Each axis spans one to four blocks. Repeat the X run at the selected
        // row and plane starts. The copies never overlap, so there are no carries.
        var run = (SignBlockRow >> (3 - (highX - lowX)));
        var rows = (0x1111UL >> (4 * (3 - (highY - lowY))));
        var planes = (0x0001000100010001UL >> (16 * (3 - (highZ - lowZ))));

        return (((run * rows) * planes) << SignBlockBit(x: lowX, y: lowY, z: lowZ));
    }
    // The first and last sign block along one axis whose closed span holds fine place `at` (0 through m_factor) of a cell
    // split into `side` blocks.
    private static (int Low, int High) SignBlocksAlong(int at, int side, int factor, ReciprocalDivisor32 byFactor) {
        // Each side divides the factor. Scale the position to reuse the lattice's exact divisor.
        var scaled = (at * side);

        return SpansHolding(at: scaled, quotient: ((int)byFactor.Divide(value: ((uint)scaled))), span: factor, count: side);
    }
    // The sign blocks along each axis of refined cell `cell`: the most, up to MostSignBlocks, whose side divides m_factor
    // and is a whole number of strides of every measured cell whose stride cells the cell's fine samples interpolate.
    // That is the widest stride the cell interpolates at where it is measured (CoarsestStride: a two-round cell's
    // sub-cells), since a finest holder's stride divides each holder's; and for a cell not measured, the widest of a
    // measured cell about it, since only those hold samples on its faces.
    private SdfLatticeAxes SignBlockSide(int cell) {
        var stride = SdfLatticeAxes.One;

        if (m_measured[cell]) {
            stride = CoarsestStride(cell: cell);
        } else {
            foreach (var (x, y, z) in CellsAround(cell: cell)) {
                stride = SdfLatticeAxes.MaxOf(left: stride, right: CoarsestStride(cell: CellIndex(x: x, y: y, z: z)));
            }
        }

        var strides = (m_factors / stride);

        return new SdfLatticeAxes(X: Side(strides: strides.X), Y: Side(strides: strides.Y), Z: Side(strides: strides.Z));
    }
    private static int Side(int strides) {

        for (var side = Math.Min(val1: MostSignBlocks, val2: strides); (side > 1); side--) {
            if ((strides % side) == 0) { return side; }
        }

        return 1;
    }
    // Splits each refined cell a fine crossing may lie in (MarkCells' mixed plane) into sign blocks (SignBlockSide) and
    // marks the blocks whose fine samples may change sign (m_signBlocks), so CrossingEdges reads only the
    // fine samples of the blocks the surface passes through. MarkCells' argument applies to each block, because every
    // fine sample's value is one of three things: a coarse or measured value; a sum, by weights of one sign summing to
    // one, of the corners of the stride cell about it (that of the finest measured cell holding it), which are coarse or
    // measured samples on the same face, edge or corner of that stride cell as the sample, and so lie in the closed box
    // of any block a whole number of those strides a side; or, in a cell where no measured cell holds the sample, such a
    // sum of its coarse cell's corners. So a block's samples read only the coarse and measured values in its closed box,
    // and in a cell that is not measured, the cell's coarse corners. The values are those CloseSheets left, a closed
    // sample's closed value among them (MeasuredValue), and every sign FineInside cached from a value a closing changed
    // is forgotten by it (ForgetSigns), so the signs CrossingEdges reads are the values' own.
    //
    // As steps: a resume point every CrossingWorkPerStep cells listed or measured fine samples read.
    private IEnumerable<bool> MarkSignBlocksSteps() {
        m_signBlocks.Resize(clear: false, length: 0, preserve: false);
        if (m_factors == SdfLatticeAxes.One) { yield break; }

        var factor = m_factors;
        var cellsX = (m_samplesX - 1);
        var words = CellPlane(plane: MixedPlane).Length;
        // Each prefix counts the mixed, refined cells in all earlier words. This gives a fine sample's
        // incident cells their listed indices without a binary search per holder or a dense fine-grid map.
        using var first = OwnedBuffer<int>.OfLength(allocator: m_allocator, clear: false, length: words, observer: m_observer);
        var listedCount = 0;

        for (var at = 0; (at < words); at++) {
            first[at] = listedCount;
            listedCount += BitOperations.PopCount(value: CellPlane(plane: MixedPlane)[at] & CellPlane(plane: RefinedPlane)[at]);
            if (((at + 1) % CrossingWorkPerStep) == 0) { yield return false; }
        }

        m_signBlocks.Resize(clear: false, length: listedCount, preserve: false);
        var visited = 0;

        for (var at = 0; (at < words); at++) {
            var row = (at / m_cellRowWords);
            var baseCell = ((cellsX * row) + ((at - (row * m_cellRowWords)) << 6));
            var index = first[at];

            for (var walk = CellPlane(plane: MixedPlane)[at] & CellPlane(plane: RefinedPlane)[at]; (walk != 0); walk &= (walk - 1)) {
                m_signBlocks[index++] = SignBlocksOf(cell: (baseCell + BitOperations.TrailingZeroCount(value: walk)));
                if (++visited >= CrossingWorkPerStep) { visited = 0; yield return false; }
            }
            if (++visited >= CrossingWorkPerStep) { visited = 0; yield return false; }
        }
        if (!m_finiteValues) { yield break; }

        // Per listed cell, which of its blocks read a value inside, and which one not inside by SureInside; a doubtful
        // value both.
        using var signs = OwnedBuffer<ulong>.OfLength(allocator: m_allocator, clear: true, length: (2 * listedCount), observer: m_observer);
        // Per listed two-round cell whose second round left a sub-cell to interpolate, where its sub-cells' signs start in
        // `nearSigns` (NearInside and NearOutside per sub-cell, at its bit of NearShape), read as its blocks' are; -1 for
        // every other cell. A sub-cell left to interpolate whose closed box holds both is one the surface entered that
        // RefineNear's test passed over (NearCells.Missed).
        using var nearAt = OwnedBuffer<int>.OfLength(allocator: m_allocator, clear: false, length: listedCount, observer: m_observer);
        var nearSubCells = 0;

        for (var index = 0; (index < listedCount); index++) {
            var cell = m_signBlocks[index].Index;
            var near = (m_measured[cell] && (m_blocks[m_cellBlocks[cell]].InterpolatesNear));

            nearAt[index] = (near ? nearSubCells : -1);
            if (near) { nearSubCells += NearShape.Of(factor: factor, stride: StrideOf(cell: cell)).SubCells; }
        }

        using var nearSigns = OwnedBuffer<byte>.OfLength(allocator: m_allocator, clear: true, length: nearSubCells, observer: m_observer);

        for (var slot = 0; (slot < m_fineValues.Length); slot++) {
            MarkSignBlocksOf(first: first, nearAt: nearAt, nearSigns: nearSigns, signs: signs, slot: slot);
            if (((slot + 1) % CrossingWorkPerStep) == 0) { yield return false; }
        }

        var missed = 0L;

        for (var index = 0; (index < listedCount); index++) {
            missed += SettleSignBlocks(index: index, nearAt: nearAt, nearSigns: nearSigns, signs: signs);
            if (((index + 1) % CrossingWorkPerStep) == 0) { yield return false; }
        }
        NearCells = (NearCells.Measured, NearCells.Interpolated, missed);
    }
    // A listed refined cell's sign blocks before any sign is read: all of them marked where a value is not finite.
    private SignBlocks SignBlocksOf(int cell) {
        var cellsX = (m_samplesX - 1);
        var cellsY = (m_samplesY - 1);
        // A refined cell is kept by the band (SdfLatticeBand.CellReach).
        var kept = CellIndex(x: (cell % cellsX), y: ((cell / cellsX) % cellsY), z: (cell / (cellsX * cellsY)));
        var side = SignBlockSide(cell: kept);

        return new SignBlocks(Cell: cell, Index: kept, Mixed: (m_finiteValues ? 0UL : SignBlockRange(highX: (side.X - 1), highY: (side.Y - 1), highZ: (side.Z - 1), lowX: 0, lowY: 0, lowZ: 0)), Side: side);
    }
    // Marks the blocks of the listed cells whose closed box holds a measured fine sample as reading its sign,
    // and its two-round cells' sub-cells.
    private void MarkSignBlocksOf(OwnedBuffer<int> first, OwnedBuffer<ulong> signs, OwnedBuffer<int> nearAt, OwnedBuffer<byte> nearSigns, int slot) {
        var factor = m_factors;
        var cellsY = (m_samplesY - 1);
        var inside = signs.GetSpan()[..m_signBlocks.Length];
        var outside = signs.GetSpan()[m_signBlocks.Length..];
        var mixed = CellPlane(plane: MixedPlane);
        var refined = CellPlane(plane: RefinedPlane);
        var value = MeasuredValue(slot: slot);

        var (readsInside, readsOutside) = ((value < 0f), !(value < SureInside));
        var key = m_fineKeys[slot];

        var (x, y, z) = FineCoordinates(key: key);

        foreach (var (cx, cy, cz) in HoldersOf(x: x, y: y, z: z)) {
            var at = (((cy + (cellsY * cz)) * m_cellRowWords) + (cx >> 6));
            var word = mixed[at] & refined[at];
            var bit = (1UL << (cx & 63));

            if ((word & bit) == 0) { continue; }
            var index = (first[at] + BitOperations.PopCount(value: word & (bit - 1)));

            var side = m_signBlocks[index].Side;

            var (lx, ly, lz) = ((x - (cx * factor.X)), (y - (cy * factor.Y)), (z - (cz * factor.Z)));
            var (blockLowX, blockHighX) = SignBlocksAlong(at: lx, side: side.X, factor: factor.X, byFactor: m_byFactor.X);
            var (blockLowY, blockHighY) = SignBlocksAlong(at: ly, side: side.Y, factor: factor.Y, byFactor: m_byFactor.Y);
            var (blockLowZ, blockHighZ) = SignBlocksAlong(at: lz, side: side.Z, factor: factor.Z, byFactor: m_byFactor.Z);
            var holding = SignBlockRange(highX: blockHighX, highY: blockHighY, highZ: blockHighZ, lowX: blockLowX, lowY: blockLowY, lowZ: blockLowZ);

            if (readsInside) { inside[index] |= holding; }
            if (readsOutside) { outside[index] |= holding; }
            if (nearAt[index] >= 0) {
                var shape = NearShape.Of(factor: factor, stride: StrideOf(cell: m_signBlocks[index].Index));

                var (low, high) = shape.Holding(lx: lx, ly: ly, lz: lz);

                shape.Mark(high: high, low: low, sign: NearSign(value: value), signs: nearSigns.AsSpan(length: shape.SubCells, start: nearAt[index]));
            }
        }
    }
    // Reads a listed cell's corners into its blocks' signs and marks the blocks that read both signs; answers the
    // sub-cells of a two-round cell the surface entered that RefineNear's test passed over.
    private long SettleSignBlocks(OwnedBuffer<ulong> signs, OwnedBuffer<int> nearAt, OwnedBuffer<byte> nearSigns, int index) {
        var factor = m_factors;
        var cellsX = (m_samplesX - 1);
        var cellsY = (m_samplesY - 1);
        var listedCount = m_signBlocks.Length;
        var inside = signs.GetSpan()[..listedCount];
        var outside = signs.GetSpan()[listedCount..];

        var (whole, cell) = (m_signBlocks[index].Cell, m_signBlocks[index].Index);
        var (cx, cy, cz) = ((whole % cellsX), ((whole / cellsX) % cellsY), (whole / (cellsX * cellsY)));
        var (sideX, sideY, sideZ) = m_signBlocks[index].Side;
        var (lastX, lastY, lastZ) = ((sideX - 1), (sideY - 1), (sideZ - 1));
        var measured = m_measured[cell];
        var all = SignBlockRange(highX: lastX, highY: lastY, highZ: lastZ, lowX: 0, lowY: 0, lowZ: 0);
        var near = (nearAt[index] >= 0);
        var shape = (near ? NearShape.Of(factor: factor, stride: StrideOf(cell: cell)) : default);
        var subCells = (near ? nearSigns.AsSpan(length: shape.SubCells, start: nearAt[index]) : default);
        var missed = 0L;

        for (var corner = 0; (corner < 8); corner++) {
            var (dx, dy, dz) = (corner & 1, (corner >> 1) & 1, (corner >> 2) & 1);
            var value = ValueAt(x: (cx + dx), y: (cy + dy), z: (cz + dz));
            // A measured cell's corner is read by the block it is a corner of, and an unmeasured cell's by them all.
            var holding = (measured ? (1UL << SignBlockBit(x: (dx * lastX), y: (dy * lastY), z: (dz * lastZ))) : all);

            if (value < 0f) { inside[index] |= holding; }
            if (!(value < SureInside)) { outside[index] |= holding; }
            if (near) { subCells[shape.Bit(x: (dx * (shape.Count.X - 1)), y: (dy * (shape.Count.Y - 1)), z: (dz * (shape.Count.Z - 1)))] |= NearSign(value: value); }
        }
        m_signBlocks[index] = (m_signBlocks[index] with { Mixed = inside[index] & outside[index] });
        if (!near) { return 0L; }

        var measuredSubCells = m_nearWords.AsSpan(length: shape.Words, start: m_blocks[m_cellBlocks[cell]].NearWord);

        for (var sub = 0; (sub < subCells.Length); sub++) {
            if ((subCells[sub] == (NearInside | NearOutside)) && !BitWords.Contains(index: sub, words: measuredSubCells)) { missed++; }
        }
        return missed;
    }
    private long EdgeEnd(long start, int axis, int length) {
        var fineX = m_fineRowLength;
        var fineY = m_fineColumnLength;

        return (start + ((axis == 0) ? length : ((axis == 1) ? (((long)length) * fineX) : ((((long)length) * fineX) * fineY))));
    }
    private Vector3 CrossingPoint(long key, float fraction) {
        var (start, axis, length) = CrossingEdge(key: key);
        var (x, y, z) = FineCoordinates(key: start);
        var along = (fraction * length);

        return (m_origin + (new Vector3(x: (x + ((axis == 0) ? along : 0f)), y: (y + ((axis == 1) ? along : 0f)), z: (z + ((axis == 2) ? along : 0f))) * ContourCell));
    }

    /// <summary>Begins <see cref="PlanSurfaceRows"/>'s listing of the crossing edges and gradient samples as resumable work
    /// (<see cref="SdfLatticeSteps"/>), whose resume points lie between the crossings' preparation's phases and every few
    /// rows, cells or samples of each long one, so a bake stage on a pool worker stops near its unit's bound; once it has
    /// ended, <see cref="PlanSurfaceRows"/> answers at once, with what the one-shot listing gives, bit for bit. A run
    /// disposed before it ended leaves the lattice part way through it, to be disposed.</summary>
    /// <returns>The listing.</returns>
    /// <exception cref="InvalidOperationException">A second round of fine samples is still to choose
    /// (<see cref="RefineNear"/>), thrown by the run's first step.</exception>
    /// <param name="maximumRows">The largest surface request. Give back a larger refinement buffer
    /// before the sign walk once the caller has consumed every refinement ticket.</param>
    public SdfLatticeSteps BeginSurfaceRowsPlan(int maximumRows = int.MaxValue) =>
        new(steps: SurfaceRowsPlanSteps(maximumRows: maximumRows), phase: () => m_contourPhase) { Geometry = Geometry };

    // The listing's steps: the crossings' preparation, the gradient samples' list and their blocks' numbering.
    private IEnumerable<bool> SurfaceRowsPlanSteps(int maximumRows = int.MaxValue) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumRows);
        if (m_surfaceRowsReleased) { throw new InvalidOperationException(message: "The surface rows have been released."); }
        if (m_gradientBlockCount >= 0) { yield break; }
        if (!m_nearPending && (m_points.Capacity > maximumRows)) {
            RefinedPoints = default;
            m_points.Free();
        }
        foreach (var _ in PrepareCrossingsSteps()) { yield return false; }
        m_contourPhase = "gradient-rows";
        foreach (var _ in ListGradientSamplesSteps()) { yield return false; }
        foreach (var _ in NumberGradientBlocks()) { yield return false; }
        m_cellMarks.Free();
    }

    /// <summary>Lists the crossing edges and gradient samples once, before allocating their answers and rows.
    /// Call after the last fine answer. The next <see cref="SurfaceRows"/> consumes this same ordering.</summary>
    /// <param name="maximumRows">The maximum number of rows in one request.</param>
    /// <returns>The total row count, additional bytes for all answers and one request, and bytes
    /// returned by <see cref="BeginReleaseSurfaceRows"/> before extraction.</returns>
    public (int Rows, long Bytes, long ReleasedBytes) PlanSurfaceRows(int maximumRows = int.MaxValue) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumRows);
        if (m_surfaceRowsReleased) { throw new InvalidOperationException(message: "The surface rows have been released."); }
        if (m_gradientBlockCount < 0) {
            RequireSynchronousGeometry(operation: nameof(BeginSurfaceRowsPlan));
            foreach (var _ in SurfaceRowsPlanSteps(maximumRows: maximumRows)) { }
        }

        var rows = checked((m_gradientSamples.Length + m_crossingKeys.Length));
        var capacity = Math.Min(val1: maximumRows, val2: rows);
        var gradients = checked((m_gradientBlockCount * SdfLatticeBand.BlockSamples));
        var bytes = ((((((long)Unsafe.SizeOf<CrossingData>()) * Math.Max(val1: 0, val2: (m_crossingKeys.Length - m_crossingData.Capacity)))
            + (12L * (Math.Max(val1: 0, val2: (gradients - m_gradientBlocks.Capacity)) + ((long)Math.Max(val1: 0, val2: (m_fineValues.Length - m_fineGradients.Capacity))))))
            + (8L * Math.Max(val1: 0, val2: (m_fineValues.Length.CeilingDivide(divisor: 64) - m_gradientAnswered.Capacity))))
            + (16L * (Math.Max(val1: 0, val2: (capacity - m_points.Capacity)) + ((long)Math.Max(val1: 0, val2: (capacity - m_surfaceEdges.Capacity))))));
        var inputs = (16L * (Math.Max(val1: capacity, val2: m_points.Capacity) + ((long)Math.Max(val1: capacity, val2: m_surfaceEdges.Capacity))));

        return (rows, bytes, ((inputs + m_gradientSamples.Bytes) + m_fineKeys.Bytes));
    }
    /// <summary>Returns the rows the contour reads the field at, once the refinement is answered, each answered by one
    /// search of the rule both readers share (<see cref="SdfEdgeRoot"/>): first the samples whose gradients it reads (a
    /// row searched for no root, its edge row zero): the corners of every crossed cell that contours whole, the coarse
    /// corners of every refined cell, whose gradients its unmeasured fine samples interpolate, and the measured corners of
    /// every crossed fine cell, which its vertex normals interpolate; then every sign-changing edge a vertex is placed by,
    /// in crossing-edge order. A closed edge keeps its lattice crossing, a row searched for no root at its linear estimate;
    /// every other edge's row starts at its start sample and searches the edge for its root, which stays on the edge inside
    /// the bracket its end signs keep, within half an 8,192th of the edge by a trial's Newton step or in a bracket an
    /// 8,192th of the edge wide, in at most eleven rounds. Answer them with <see cref="AnswerSurface"/>.</summary>
    /// <returns>The rows' points, in the lattice's frame, with weight one, and their edge rows
    /// (<see cref="SdfEdgeRoot.EdgeRow"/>, lengths in the lattice's frame), one a point, in the order
    /// <see cref="AnswerSurface"/> takes their answers. The memory is the lattice's, valid until
    /// <see cref="BeginReleaseSurfaceRows"/> or disposal.</returns>
    /// <exception cref="InvalidOperationException">A second round of fine samples is still to choose
    /// (<see cref="RefineNear"/>).</exception>
    public (ReadOnlyMemory<Vector4> Points, ReadOnlyMemory<Vector4> Edges) SurfaceRows() {
        if (m_gradientBlockCount < 0) { RequireSynchronousGeometry(operation: nameof(BeginSurfaceRows)); }
        foreach (var _ in SurfaceRowsSteps()) { }
        return ListedSurfaceRows;
    }
    /// <summary>Begins <see cref="SurfaceRows"/> as resumable work (<see cref="SdfLatticeSteps"/>): the listing
    /// <see cref="BeginSurfaceRowsPlan"/> runs, where it has not run, then the rows, with a resume point every few thousand
    /// of them; once it has ended, <see cref="ListedSurfaceRows"/> holds what <see cref="SurfaceRows"/> returns, bit for
    /// bit. When using windows, answer each in order before issuing the next.</summary>
    /// <param name="first">The global index of the next row to list.</param>
    /// <param name="maximumRows">The request capacity used for <see cref="PlanSurfaceRows"/>.</param>
    /// <returns>The run.</returns>
    public SdfLatticeSteps BeginSurfaceRows(int first = 0, int maximumRows = int.MaxValue) =>
        new(steps: SurfaceRowsSteps(first: first, maximumRows: maximumRows)) { Geometry = Geometry };

    /// <summary>Gets the rows of the last completed request. End the borrow before listing another
    /// request, calling <see cref="BeginReleaseSurfaceRows"/> or disposing the lattice.</summary>
    public (ReadOnlyMemory<Vector4> Points, ReadOnlyMemory<Vector4> Edges) ListedSurfaceRows =>
        (m_points.Memory[..m_surfaceLength], m_surfaceEdges.Memory[..m_surfaceLength]);

    /// <summary>Gives back the surface inputs after the last <see cref="AnswerSurface"/>. No caller
    /// may still hold the rows or ask for them again. Contouring uses the answered planes and crossings.</summary>
    /// <returns>The release, resumed between runs of native pages.</returns>
    public SdfLatticeSteps BeginReleaseSurfaceRows() => new(ReleaseSurfaceRows());

    private IEnumerable<bool> ReleaseSurfaceRows() {
        if (m_gradientBlockCount < 0) { throw new InvalidOperationException(message: "The surface rows have not been planned."); }
        m_surfaceRowsReleased = true;
        m_surfaceLength = 0;
        RefinedPoints = default;
        m_points.Free();
        m_surfaceEdges.Free();
        foreach (var _ in m_gradientSamples.Release()) { yield return false; }
        foreach (var _ in m_fineKeys.Release()) { yield return false; }
    }
    // SurfaceRows' steps: the listing, the rows' storage, then each row, a resume point every CrossingWorkPerStep rows.
    private IEnumerable<bool> SurfaceRowsSteps(int first = 0, int maximumRows = int.MaxValue) {
        foreach (var _ in SurfaceRowsPlanSteps(maximumRows: maximumRows)) { yield return false; }

        var rows = PlanSurfaceRows(maximumRows: maximumRows).Rows;
        var listed = m_gradientSamples.Length;

        if (((uint)first) > ((uint)rows)) { throw new ArgumentOutOfRangeException(paramName: nameof(first)); }
        var count = Math.Min(val1: (rows - first), val2: maximumRows);
        var next = (m_surfaceFirst + m_surfaceLength);
        var continued = ((first != 0) || ((m_surfaceLength != 0) && (next < rows)));

        if (continued && ((first != next) || (first != m_surfaceAnswered) ||
            (count > m_points.Capacity) || (count > m_surfaceEdges.Capacity))) {
            throw new InvalidOperationException(message: "The next surface request must follow the last answered window and fit its storage.");
        }
        m_surfaceLength = 0;
        m_surfaceFirst = first;
        if (first == 0) {
            // Allocate the indexed answers once. Later windows overwrite only the two
            // input vectors, after the request's last answer has consumed their edge signs.
            m_surfaceAnswered = 0;
            RefinedPoints = default;
            if (m_points.Capacity < count) { m_points.Free(); }
            if (m_surfaceEdges.Capacity < count) { m_surfaceEdges.Free(); }
            foreach (var _ in PrepareCrossingAnswers()) { yield return false; }
            foreach (var _ in Initialize(m_gradientBlocks, (m_gradientBlockCount * SdfLatticeBand.BlockSamples))) { yield return false; }
            m_fineGradients.Resize(m_fineValues.Length, clear: false, preserve: false);
            foreach (var _ in Initialize(m_gradientAnswered, m_fineValues.Length.CeilingDivide(divisor: 64), preserve: true)) { yield return false; }
        }
        m_points.Resize(count, clear: false, preserve: false);
        m_surfaceEdges.Resize(count, clear: false, preserve: false);
        yield return false;

        var end = (first + count);

        for (var at = first; (at < end);) {
            var stop = (at + Math.Min(val1: CrossingWorkPerStep, val2: (end - at)));

            ListSurfaceRows(first: at, listed: listed, stop: stop);
            at = stop;
            yield return false;
        }
        m_surfaceLength = count;
    }
    // Lists the surface rows from `first` below `stop`: the gradient samples' (the first `listed`), then the crossings'.
    private void ListSurfaceRows(int first, int stop, int listed) {
        var points = m_points.GetSpan();
        var edges = m_surfaceEdges.GetSpan();
        var fine = ContourCell;

        var scale = m_factors;

        for (var index = first; (index < Math.Min(val1: stop, val2: listed)); index++) {
            var sample = m_gradientSamples[index];

            var (fx, fy, fz) = ((sample < 0) ? FineCoordinates(key: m_fineKeys[~sample]) :
                (((sample % m_samplesX) * scale.X), (((sample / m_samplesX) % m_samplesY) * scale.Y), ((sample / (m_samplesX * m_samplesY)) * scale.Z)));

            points[(index - m_surfaceFirst)] = new Vector4(value: (m_origin + (new Vector3(x: fx, y: fy, z: fz) * fine)), w: 1f);
            edges[(index - m_surfaceFirst)] = default;
        }
        for (var edge = Math.Max(val1: 0, val2: (first - listed)); (edge < (stop - listed)); edge++) {
            var key = m_crossingKeys[edge];
            var row = ((listed + edge) - m_surfaceFirst);

            var (start, axis, length) = CrossingEdge(key: key);
            var (x, y, z) = FineCoordinates(key: start);

            if (m_crossingData[edge].Closed) {
                points[row] = new Vector4(value: CrossingPoint(fraction: LinearCrossing(axis: axis, length: length, x: x, y: y, z: z), key: key), w: 1f);
                edges[row] = default;
                continue;
            }

            // A transition edge's unmeasured end reads the value its coarse corners interpolate, whose sign the contour's
            // topology keeps; its root is searched along the edge as a measured one is. Inside a union the interpolated
            // value is no distance (a layer thinner than a coarse cell measures to the face it shares with its
            // neighbour), so its linear estimate lands off the surface, by up to that layer's thickness.
            var (ex, ey, ez) = ((x + ((axis == 0) ? length : 0)), (y + ((axis == 1) ? length : 0)), (z + ((axis == 2) ? length : 0)));
            var along = (((axis == 0) ? fine.X : ((axis == 1) ? fine.Y : fine.Z)) * length);

            var end = Sample(x: ex, y: ey, z: ez);
            var begin = Sample(x: x, y: y, z: z);

            points[row] = new Vector4(value: (m_origin + (new Vector3(x: x, y: y, z: z) * fine)), w: 1f);
            edges[row] = SdfEdgeRoot.EdgeRow(axis: axis, endMeasured: end.Measured, endValue: end.Value, length: along, startMeasured: begin.Measured, startValue: begin.Value);
        }
    }

    /// <summary>Returns where each searched crossing's root landed, once <see cref="AnswerSurface"/> has answered every
    /// row: a diagnostic reading of the search, which no stage of the bake asks for.</summary>
    /// <returns>Each searched root's point, in the lattice's frame, in crossing-edge order; its weight is one when a trial's
    /// gradient stands for the crossing's, zero when the search's final probe at the root measured it.</returns>
    public Vector4[] Roots() {
        if (!m_crossingAnswersReady) { return []; }
        var roots = new List<Vector4>(capacity: m_crossingData.Length);

        for (var edge = 0; (edge < m_crossingData.Length); edge++) {
            ref readonly var data = ref m_crossingData[edge];

            if (data.Searched) { roots.Add(item: new Vector4(value: CrossingPoint(fraction: data.Position, key: m_crossingKeys[edge]), w: (data.Measured ? 1f : 0f))); }
        }

        return [.. roots];
    }
    /// <summary>Answers a run of the rows <see cref="SurfaceRows"/> named with their searches' answers: a sample's
    /// gradient, a closed crossing's gradient and value, or a searched crossing's root, with the gradient and value
    /// there.</summary>
    /// <param name="first">The global index in <see cref="SurfaceRows"/> order. Answer the current window consecutively.</param>
    /// <param name="values">The field's value at each row's root (a row searched for no root: its point): negative inside.</param>
    /// <param name="answers"><see cref="SdfEdgeRoot.AnswerWords"/> words a row: the field's gradient there, in field
    /// units per world unit along the lattice's axes, the root's position along its edge as a share of it, and the
    /// search's flags. A field need not be a true distance (a scope, a flare or a non-uniform scale bounds it below the
    /// distance, a superellipsoid only approximates one), so the contour reads a value as a distance only through the
    /// gradient's magnitude.</param>
    /// <exception cref="ArgumentException">The run reaches past the rows, its values and answers name different rows, or
    /// a searched crossing's value, position or flags are not finite or its position lies off its edge.</exception>
    public void AnswerSurface(int first, ReadOnlySpan<float> values, ReadOnlySpan<float> answers) {
        if (m_surfaceRowsReleased) { throw new InvalidOperationException(message: "The surface rows have been released."); }
        var words = ((int)SdfEdgeRoot.AnswerWords);
        var listed = m_gradientSamples.Length;
        var cell = ContourCell;
        var maxStep = ((double)Math.Max(val1: cell.X, val2: Math.Max(val1: cell.Y, val2: cell.Z)));

        var windowed = ((m_surfaceFirst != 0) || (m_surfaceLength != (listed + m_crossingKeys.Length)));

        if ((first < m_surfaceFirst) || ((first - m_surfaceFirst) > (m_surfaceLength - values.Length)) ||
            (windowed && (first != m_surfaceAnswered)) || (answers.Length != (((long)words) * values.Length))) {
            throw new ArgumentException(message: "A surface answer holds one value and one search answer per row it names.");
        }

        for (var index = 0; (index < values.Length); index++) {
            var answer = answers.Slice(length: words, start: (words * index));
            var gradient = new Vector3(x: answer[0], y: answer[1], z: answer[2]);
            var row = (first + index);

            if (row >= listed) {
                ref var data = ref m_crossingData[(row - listed)];

                var magnitude = gradient.Length();

                data.HasNormal = (magnitude > 1.0e-12f);
                data.Normal = (data.HasNormal ? (gradient / magnitude) : default);
                if (data.Closed) {
                    // A synthetic crossing lies on the sheet the lattice closed. Its
                    // field probe can still see the opposite face, or the flat bottom
                    // beside a displaced rim. Neither is a tangent to that closure.
                    var (corner, along, _) = CrossingEdge(key: m_crossingKeys[(row - listed)]);
                    var outward = (FineInside(key: corner) ? 1f : -1f);

                    if ((outward * gradient[along]) <= 0f) {
                        data.HasNormal = true;
                        data.Normal = default;
                        data.Normal[along] = outward;
                    }
                    continue;
                }

                var (position, flags) = (answer[3], answer[4]);

                if (!float.IsFinite(f: values[index]) || !float.IsFinite(f: flags) || !((position >= 0f) && (position <= 1f))) {
                    throw new ArgumentException(message: "A searched crossing's answer must be finite, its root on its edge.");
                }
                data.Searched = true;
                data.Position = position;
                var bracketed = ((((int)flags) & ((int)SdfEdgeRoot.BracketedFlag)) != 0);

                data.Measured = ((((int)flags) & ((int)SdfEdgeRoot.MeasuredFlag)) != 0);
                // At the junction of two branches a blended gradient can belong to the
                // other wall. The bracket still locates the root, but its outside direction
                // cannot point against this edge's sign change.
                var (_, axis, length) = CrossingEdge(key: m_crossingKeys[(row - listed)]);
                data.RejectNormal = ((m_surfaceEdges[(row - m_surfaceFirst)].X < 0f) ? (gradient[axis] < 0f) : (gradient[axis] > 0f));
                // A transition's interpolated end may have the opposite sign from the field. A
                // search outside its tolerance against that end supplies no tangent plane.
                if (data.HasNormal && !bracketed) {
                    var reach = (length * maxStep);
                    var distance = Math.Clamp(value: (values[index] / magnitude), min: -reach, max: reach);

                    data.RejectNormal |= (Math.Abs(value: distance) > (reach * SdfEdgeRoot.Tolerance));
                }
                continue;
            }

            var sample = m_gradientSamples[row];

            if (sample >= 0) {
                GradientSlot(x: (sample % m_samplesX), y: ((sample / m_samplesX) % m_samplesY), z: (sample / (m_samplesX * m_samplesY))) = gradient;
            } else {
                var slot = ~sample;

                m_fineGradients[slot] = gradient;
                BitWords.Add(index: slot, words: m_gradientAnswered.GetSpan());
            }
        }
        m_surfaceAnswered = (first + values.Length);
    }

    // List the samples the contour needs, in first-use order, as steps: a resume point every CrossingWorkPerStep cells
    // and crossed fine cells walked. A measured corner already has its fine slot.
    private IEnumerable<bool> ListGradientSamplesSteps() {
        // Only real samples get gradient requests. Mark their storage slots, not the virtual grid addresses: a coarse
        // sample by the band's numbering of its place (a corner of a crossed or refined cell lies in a kept block,
        // SdfLatticeBand.CellReach), a measured fine sample past those by its slot.
        var coarsePlaces = m_band.CellCapacity;
        var seenWords = checked((int)((coarsePlaces + ((long)m_fineValues.Length)).CeilingDivide(divisor: 64L)));
        using var seen = OwnedBuffer<ulong>.OfLength(allocator: m_allocator, clear: false, length: seenWords, observer: m_observer);

        foreach (var _ in Initialize(seen, seenWords)) { yield return false; }
        m_gradientSamples.Clear();

        var crossed = 0;
        var words = CellPlane(plane: CrossedPlane).Length;
        var work = 0;

        // A certified sign at every holder also certifies their interpolation. A refined cell
        // outside that mixed set contributes no fine crossing and needs no gradient of its own.
        for (var at = 0; (at < words); at++) {
            var cells = CellPlane(plane: CrossedPlane)[at] | CellPlane(plane: RefinedPlane)[at];

            if (Certificate.Enabled) {
                var relevant = CrossingCells(at: at);

                CertifiedGradientCells += BitOperations.PopCount(value: cells & ~relevant);
                cells = relevant;
            }
            for (var walk = cells; (walk != 0UL); walk &= (walk - 1UL)) {
                var bit = BitOperations.TrailingZeroCount(value: walk);

                var (x, y, z, _) = CellAt(at: at, bit: bit);

                ListCellGradients(seen: seen.GetSpan(), x: x, y: y, z: z);
                work++;
                if ((CellPlane(plane: RefinedPlane)[at] & (1UL << bit)) != 0UL) {
                    // This refined cell's crossed fine cells, which CrossingEdges listed in this order.
                    for (; ((crossed < m_crossedFineCells.Length) && ListFineCellGradients(coarsePlaces: coarsePlaces, crossed: crossed, seen: seen, x: x, y: y, z: z)); crossed++) {
                        if ((++work) >= CrossingWorkPerStep) {
                            work = 0;
                            yield return false;
                        }
                    }
                }
                if (work >= CrossingWorkPerStep) {
                    work = 0;
                    yield return false;
                }
            }
            if ((++work) >= CrossingWorkPerStep) {
                work = 0;
                yield return false;
            }
        }
    }
    // Coarse corners are already in coarse coordinates. Number them in their original first-use order.
    private void AddCoarseGradient(Span<ulong> seen, int x, int y, int z) {
        var index = CellIndex(x: x, y: y, z: z);

        if (index < 0) { throw new InvalidOperationException(message: "A gradient sample lies outside the lattice's band."); }
        if (BitWords.Contains(index: index, words: seen)) { return; }
        BitWords.Add(index: index, words: seen);
        m_gradientSamples.Add(item: (x + (m_samplesX * (y + (m_samplesY * z)))));
        WantGradients(block: m_band.BlockOf(x: x, y: y, z: z));
    }
    private void ListCellGradients(Span<ulong> seen, int x, int y, int z) {
        for (var offset = 0; (offset < 8); offset++) {
            AddCoarseGradient(seen: seen, x: (x + (offset & 1)), y: (y + ((offset >> 1) & 1)), z: (z + (offset >> 2)));
        }
    }
    // NumberPlace shares a measured slot across every holder of the corner. Its key stays at that slot
    // through both rounds, so listing a fine gradient needs no second coordinate or holder lookup.
    private void AddFineGradient(Span<ulong> seen, int coarsePlaces, int slot) {
        var index = (coarsePlaces + slot);

        if (BitWords.Contains(index: index, words: seen)) { return; }
        BitWords.Add(index: index, words: seen);
        m_gradientSamples.Add(item: ~slot);
    }
    private bool ListFineCellGradients(OwnedBuffer<ulong> seen, int coarsePlaces, int crossed, int x, int y, int z) {
        var factor = m_factors;
        var key = m_crossedFineCells[crossed].Corner;

        var (fx, fy, fz) = FineCoordinates(key: key);
        var (lx, ly, lz) = ((fx - (x * factor.X)), (fy - (y * factor.Y)), (fz - (z * factor.Z)));
        if ((((uint)lx) >= ((uint)factor.X)) || (((uint)ly) >= ((uint)factor.Y)) || (((uint)lz) >= ((uint)factor.Z))) { return false; }

        var words = seen.GetSpan();
        Span<StrideCorner> strideCorners = stackalloc StrideCorner[8];
        // Consecutive crossed cells share their entire X face. Interior corners of an unmeasured
        // cell use only the coarse gradients already listed for it. Boundary samples can have other holders.
        var sharesFace = ((lx > 0) && (crossed > 0) && (m_crossedFineCells[(crossed - 1)].Corner == (key - 1)));
        var block = BlockOfCell(x: x, y: y, z: z);

        for (var offset = (sharesFace ? 1 : 0); (offset < 8); offset += (sharesFace ? 2 : 1)) {
            var (dx, dy, dz) = (offset & 1, (offset >> 1) & 1, (offset >> 2));
            var (cx, cy, cz) = ((lx + dx), (ly + dy), (lz + dz));
            // ListCellGradients has already marked this cell's eight coarse corners.
            var (onX, onY, onZ) = (OnCellFace(at: cx, factor: factor.X), OnCellFace(at: cy, factor: factor.Y), OnCellFace(at: cz, factor: factor.Z));
            if (onX && onY && onZ) { continue; }
            var border = (onX || onY || onZ);

            if (!border && (block < 0)) { continue; }
            var slot = (border ? FineSlot(cx: x, cy: y, cz: z, lx: cx, ly: cy, lz: cz) : ReadSlot(block: block, lx: cx, ly: cy, lz: cz));

            if (slot >= 0) {
                AddFineGradient(coarsePlaces: coarsePlaces, seen: words, slot: slot);
                continue;
            }

            // An off-stride corner interpolates the gradients of its finest holder's stride cell.
            var count = StrideCorners(corners: strideCorners, x: (fx + dx), y: (fy + dy), z: (fz + dz));

            foreach (var corner in strideCorners[..count]) {
                var cell = FineCell(x: corner.X, y: corner.Y, z: corner.Z);

                if (TryCoarse(cell: cell, x: out var sx, y: out var sy, z: out var sz)) {
                    AddCoarseGradient(seen: words, x: sx, y: sy, z: sz);
                } else if (FineSlot(cx: cell.X, cy: cell.Y, cz: cell.Z, lx: cell.LX, ly: cell.LY, lz: cell.LZ) is var measured and >= 0) {
                    AddFineGradient(coarsePlaces: coarsePlaces, seen: words, slot: measured);
                }
            }
        }
        return true;
    }
    // Closes the sheets thinner than the fine cell in the cells Refine saw one cross, which the fine samples alone leave
    // holed, fray into slivers where they thin to a knife edge, and contour as two faces closer than a vertex's placement
    // can tell apart. A measured fine sample inside such a sheet reads as inside by half the field's change over a fine
    // step, so the sheet contours one fine cell thick about it; where one passed between two measured fine samples of a
    // line, both outside, the nearer continues the opposite fall through its zero (a quarter step inside at least).
    // A sheet one sample thick stepping diagonally across the lattice is joined along the faces
    // its steps share. Lattice.TryCrossingNormal keeps the crossings beside a closed sample where the values put them.
    // As steps: a resume point every CloseVisitsPerStep samples visited or closed.
    private IEnumerable<bool> CloseSheetsSteps() {
        // The offset has already closed an outward floor. Applying the unshifted sheet
        // heuristic again can turn interpolated approaches to a clip plane into false solids.
        if ((m_factors == SdfLatticeAxes.One) || (FloorOffset > 0f)) {
            yield break;
        }

        var factor = m_factors;
        int[] fine = [(((m_samplesX - 1) * factor.X) + 1), (((m_samplesY - 1) * factor.Y) + 1), (((m_samplesZ - 1) * factor.Z) + 1)];
        var cell = ContourCell;
        float[] spacing = [cell.X, cell.Y, cell.Z];
        var step = VectorFunctions.MinComponent(value: cell);
        var closing = new Dictionary<long, float>(comparer: PackedIntPairComparer.Instance);
        var p = new int[3];

        long Key(Span<int> at) => FineKey(x: at[0], y: at[1], z: at[2]);
        bool Coarse(Span<int> at) => (((at[0] % factor.X) == 0) && ((at[1] % factor.Y) == 0) && ((at[2] % factor.Z) == 0));
        bool Within(Span<int> at) => ((at[0] >= 0) && (at[1] >= 0) && (at[2] >= 0) && (at[0] < fine[0]) && (at[1] < fine[1]) && (at[2] < fine[2]));
        var neighbour = new int[3];
        // A measured neighbour contributes to the slope. All six neighbours, including
        // any interpolated just beyond the measured grid, contribute to the inside depth.
        (float Slope, float Deepest) Neighbours(Span<int> at, float value, int read = -1,
            (bool Measured, float Value) low = default, (bool Measured, float Value) high = default) {
            var slope = 0f;
            var deepest = 0f;

            for (var axis = 0; (axis < 3); axis++) {
                for (var direction = -1; (direction <= 1); direction += 2) {
                    var sample = ((direction < 0) ? low : high);

                    if (axis != read) {
                        neighbour[0] = at[0];
                        neighbour[1] = at[1];
                        neighbour[2] = at[2];
                        neighbour[axis] += direction;
                        if (!Within(at: neighbour)) { continue; }
                        sample = Sample(x: neighbour[0], y: neighbour[1], z: neighbour[2]);
                    }
                    deepest = MathF.Min(x: deepest, y: sample.Value);
                    if (sample.Measured) { slope = MathF.Max(x: slope, y: (MathF.Abs(x: (value - sample.Value)) / spacing[axis])); }
                }
            }
            return (slope, deepest);
        }
        void Close(long key, float slope, float depth) => closing.TryAdd(key: key, value: -MathF.Max(x: depth, y: MathF.Max(x: ((0.25f * step) * slope), y: 1.0e-7f)));
        var side = new int[3];
        var beside = new int[3];

        foreach (var _ in BandSurfaceSlope()) { yield return false; }
        var clear = ((0.1f * step) * m_surfaceSlope!.Value);
        // Whether a fine sample lies inside a sheet: inside, outside a step to either side along some axis by more than a
        // tenth of the field's typical change over a step, which a surface grazing the line within its samples' noise is
        // not, and no neighbour deeper inside than those two lie outside, as a solid's edge or corner, which a line near it
        // also crosses twice within a step, would hold, nor a line beside it inside for two steps (Thickens), as a wedge
        // too acute for its neighbours to reach deep would; with `thinner`, a sheet whose crossings on that line lie less
        // than a step apart.
        bool Sheet(Span<int> at, float value, bool thinner, out float slope, bool continuing = false) {
            slope = 0f;

            var deepest = float.NaN;

            for (var axis = 0; (axis < 3); axis++) {
                side[0] = at[0];
                side[1] = at[1];
                side[2] = at[2];
                side[axis]--;
                if (!Within(at: side)) { continue; }
                var low = Sample(x: side[0], y: side[1], z: side[2]);

                if (!(low.Value > clear)) { continue; }
                side[axis] += 2;
                if (!Within(at: side)) { continue; }
                var high = Sample(x: side[0], y: side[1], z: side[2]);

                if (!(high.Value > clear) || (thinner && !(((-value / (low.Value - value)) + (-value / (high.Value - value))) < 1f))) { continue; }
                if (float.IsNaN(f: deepest)) { (slope, deepest) = Neighbours(at: at, high: high, low: low, read: axis, value: value); }

                if ((deepest > -MathF.Max(x: low.Value, y: high.Value)) &&
                    (continuing || !Thickens(at: at, axis: axis, first: (at[axis] - 1), last: (at[axis] + 1)))) {
                    return true;
                }
            }

            return false;
        }
        // Whether a fine line parallel to fine sample `at`'s line along `axis`, up to Reach fine steps from it across or
        // diagonally, holds two neighbouring samples inside from `first` to `last` along it, widened by its distance
        // (Refine's Thickens at the fine spacing): a solid's acute edge or wedge, which a line crosses near its tip or
        // grazes, thickens within a few fine steps beside it into the body, where a sheet thinner than a fine step does
        // not.
        bool Thickens(Span<int> at, int axis, int first, int last, bool adjacentPair = false) {
            var u = ((axis + 1) % 3);
            var v = ((axis + 2) % 3);
            var reach = (adjacentPair ? 1 : 3);

            for (var distance = 1; (distance <= reach); distance++) {
                var pad = (adjacentPair ? 0 : distance);

                for (var direction = 0; (direction < 8); direction++) {
                    var (du, dv) = (direction switch { 0 => (1, 0), 1 => (-1, 0), 2 => (0, 1), 3 => (0, -1), 4 => (1, 1), 5 => (1, -1), 6 => (-1, 1), _ => (-1, -1) });

                    var run = 0;

                    for (var step = (first - pad); (step <= (last + pad)); step++) {
                        beside[0] = at[0];
                        beside[1] = at[1];
                        beside[2] = at[2];
                        beside[u] += (du * distance);
                        beside[v] += (dv * distance);
                        beside[axis] = step;
                        if (!Within(at: beside)) {
                            run = 0;
                            continue;
                        }
                        run = (FineInside(x: beside[0], y: beside[1], z: beside[2]) ? (run + 1) : 0);
                        if (run >= 2) {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        int SheetAxes(int x, int y, int z) => ((CellIndex(x: x, y: y, z: z) is var cell and >= 0) ? m_thin[cell] : 0);

        // A thin sheet against a solid can leave air between adjacent inside samples. The line
        // must descend into solid to both sides. Project the steeper descent back across the
        // interval to find the possible maximum. Only a positive reading of the actual field
        // above its rounding unit can open a gap. Keep the thin side's sample inside and
        // represent that narrow opening on the steeper side, as the sheet correction does
        // for a thin solid. The common edge and normal checks apply to both corrections.
        void OpenGap(SdfFieldEvaluator field, int axes, int x, int y, int z, long key, float value) {
            Span<int> at = stackalloc int[3] { x, y, z };

            for (var axis = 0; (axis < 3); axis++) {
                if ((axes & (1 << axis)) == 0) { continue; }
                var centre = at[axis];

                if ((centre == 0) || ((centre + 1) >= fine[axis])) { continue; }
                at[axis] = (centre - 1);
                var measuredLow = TrySampleValue(x: at[0], y: at[1], z: at[2], value: out var low);

                at[axis] = (centre + 1);
                var measuredHigh = TrySampleValue(x: at[0], y: at[1], z: at[2], value: out var high);

                at[axis] = centre;
                if (!measuredLow || !measuredHigh || (low >= 0f) || (high >= 0f)) { continue; }

                var direction = ((low > high) ? -1 : 1);
                var next = MathF.Max(x: low, y: high);
                var reach = (value - MathF.Min(x: low, y: high));

                if (!float.IsFinite(f: reach) || !(((reach + value) + next) > 0f)) { continue; }
                var beyond = (centre + (2 * direction));

                if ((beyond < 0) || (beyond >= fine[axis])) { continue; }
                at[axis] = beyond;
                var measuredFar = TrySampleValue(x: at[0], y: at[1], z: at[2], value: out var far);

                at[axis] = centre;
                var other = (next - far);

                if (!measuredFar || !((other > 0f) && (other <= reach)) || ((other == reach) && (direction < 0))) { continue; }

                var point = (m_origin + (cell * new Vector3(x: x, y: y, z: z)));

                point[axis] += ((direction * spacing[axis]) * (0.5f + ((0.5f * (next - value)) / reach)));
                var sample = FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: point));

                if (!field.TryDistance(position: sample, distance: out var distance, material: out _) || (distance.Value <= 1)) { continue; }
                // Interpolating from the sheet's negative sample to this value puts
                // the near wall at its measured depth. A fixed lift could push that
                // wall onto the opposite branch of the field and reverse its normal.
                _ = closing.TryAdd(key: key, value: (reach + next));
                return;
            }
        }

        // The first pass visits the measured fine samples in slot order. Adjacent samples
        // share their pair, but a coarse endpoint or one outside the marked cells never
        // visits it. Deduplicate by the actual earlier visit, preserving the order of ties.
        void SheetVisit(int visit) {
            var key = m_fineKeys[visit];

            var (x, y, z) = FineCoordinates(key: key);
            var (cx, cy, cz, _, _, _) = FineCell(x: x, y: y, z: z);
            var axes = SheetAxes(x: cx, y: cy, z: cz);

            if (axes == 0) { return; }

            var value = MeasuredValue(slot: visit);

            if (value < 0f) {
                p[0] = x;
                p[1] = y;
                p[2] = z;
                if (Sheet(p, value, thinner: true, out var slope)) {
                    Close(depth: ((0.5f * step) * slope), key: key, slope: 0f);
                } else if (((axes >> ContactShift) != 0) && (ContactField is { } field)) {
                    OpenGap(axes: (axes >> ContactShift), field: field, key: key, value: value, x: x, y: y, z: z);
                }
                return;
            }

            for (var axis = 0; (axis < 3); axis++) {
                p[0] = x;
                p[1] = y;
                p[2] = z;
                var centre = p[axis];

                if ((centre == 0) || ((centre + 1) >= fine[axis])) { continue; }
                p[axis]--;
                var low = Sample(x: p[0], y: p[1], z: p[2]);

                if (low.Value < 0f) { continue; }
                p[axis] += 2;
                var high = Sample(x: p[0], y: p[1], z: p[2]);

                if (high.Value < 0f) { continue; }

                // The two possible four-point lines share the middle sample and both
                // neighbours. Fetch the fourth only if the field already falls towards a
                // measured pair on this side. An outer value may be interpolated.
                for (var direction = 1; (direction >= -1); direction -= 2) {
                    var forward = (direction > 0);
                    var other = (forward ? high : low);
                    var outer = (forward ? low : high);

                    if (!other.Measured || !(outer.Value > value)) { continue; }
                    p[axis] = (centre + (2 * direction));
                    if ((p[axis] < 0) || (p[axis] >= fine[axis])) { continue; }
                    var far = Sample(x: p[0], y: p[1], z: p[2]);

                    if (!(far.Value > other.Value)) { continue; }

                    p[axis] = (centre + direction);
                    var otherKey = -1L;

                    if (!Coarse(at: p)) {
                        var (ox, oy, oz, lx, ly, lz) = FineCell(x: p[0], y: p[1], z: p[2]);
                        var slot = FineSlot(cx: ox, cy: oy, cz: oz, lx: lx, ly: ly, lz: lz);

                        if ((slot >= 0) && (slot < visit) && (SheetAxes(x: ox, y: oy, z: oz) != 0)) { continue; }
                        otherKey = Key(at: p);
                    }
                    var firstKey = (forward ? key : otherKey);
                    var secondKey = (forward ? otherKey : key);
                    var before = (forward ? low : far);
                    var first = (forward ? value : low.Value);
                    var second = (forward ? high.Value : value);
                    var further = (forward ? far : high);
                    // PassesBetween uses a fraction clamped to [0, 1]. Even the full fall
                    // must take the first value below zero before either stencil can help.
                    if (!(first < (before.Value - first))) { continue; }

                    p[axis] = (forward ? centre : (centre - 1));
                    var (firstSlope, firstDepth) = Neighbours(at: p, high: (true, second), low: before, read: axis, value: first);
                    p[axis]++;
                    var (secondSlope, secondDepth) = Neighbours(at: p, high: further, low: (true, first), read: axis, value: second);
                    var deepest = MathF.Min(x: firstDepth, y: secondDepth);

                    // The final two falls must meet inside. The positive allowance used to ask for more
                    // samples would turn parallel grazes just beyond a wedge tip into a second shell.
                    // A wedge that thickens a few lines later can still cross this line twice. Stopping
                    // closure before it reaches the first measured inside row would detach its rim.
                    // When both rows already enter the solid on an adjacent line, they bound a side
                    // wall. Closing the outside pair would push a strip beyond that wall.
                    var reach = (spacing[axis] * MathF.Max(x: firstSlope, y: secondSlope));

                    if ((deepest < (-0.5f * reach)) || !PassesBetween(before.Value, first, second, further.Value, reach, tolerance: 0f) ||
                        Thickens(p, axis, (p[axis] - 1), p[axis], adjacentPair: true)) {
                        continue;
                    }

                    // At an exact tie beside an unmeasured block the preferred endpoint
                    // may see only a flat measured neighbour. The opposite endpoint is
                    // equally near. Use its measured slope only as far as both falls agree.
                    if (first == second) {
                        var shared = MathF.Min(x: MathF.Max(x: firstSlope, y: secondSlope),
                            y: (MathF.Min(x: (before.Value - first), y: (further.Value - second)) / spacing[axis]));

                        firstSlope = MathF.Max(x: firstSlope, y: shared);
                        secondSlope = MathF.Max(x: secondSlope, y: shared);
                    }
                    var takeFirst = (((first <= second) && (firstKey >= 0)) || (secondKey < 0));
                    var nearer = (takeFirst ? (Key: firstKey, Value: first, Slope: firstSlope) : (Key: secondKey, Value: second, Slope: secondSlope));

                    // A sheet that passed between the pair lies within half a step of the nearer: one farther off is a
                    // surface the samples beyond the pair, interpolated across a coarse cell, misread as falling.
                    // Continue the opposite fall through its zero to the nearer endpoint. Mirroring the near value
                    // alone puts the crossing on the wrong side of the sheet where its two slopes differ.
                    if ((nearer.Key >= 0) && (nearer.Value <= ((0.5f * spacing[axis]) * nearer.Slope))) {
                        var depth = (takeFirst ? (further.Value - (2f * second)) : (before.Value - (2f * first)));

                        Close(key: nearer.Key, slope: nearer.Slope, depth: MathF.Max(x: nearer.Value, y: depth));
                    }
                }
            }
        }

        // Only marked cells participate in the first pass. Alternating faces
        // still need the second pass even on a lattice with no marked sheets.
        for (var visit = 0; (m_hasThin && (visit < m_fineKeys.Length)); visit++) {
            SheetVisit(visit: visit);
            if (((visit + 1) % CloseVisitsPerStep) == 0) { yield return false; }
        }

        var closed = 0;

        foreach (var (key, value) in closing) {
            CloseSample(key: key, value: value);
            if (((++closed) % CloseVisitsPerStep) == 0) { yield return false; }
        }

        // A sheet one sample thick that steps across the lattice diagonally holds its inside samples at the opposite
        // corners of a face, which the contour cuts apart (an ambiguous face separates its inside corners), leaving a slit
        // along every step. Where both inside corners lie in a sheet (outside on either side along some axis), the face's
        // outside corner nearer the sheet closes, so the steps join along a face.
        var corner = new int[3];
        var chosenAt = new int[3];
        var keys = new long[4];
        var values = new float[4];
        // Only a face with four real samples can close. A known sign is enough
        // to reject a neighbour. On a miss read only measured or coarse values:
        // interpolating a missing corner cannot turn it into a real sample.
        bool Different(long key, int x, int y, int z, bool inside) {
            if (m_cacheFineSigns) {
                var word = (((int)key) >> 6);
                var bit = (1UL << (((int)key) & 63));

                if ((m_signKnown[word] & bit) != 0) { return (((m_signInside[word] & bit) != 0) != inside); }
            }
            return (TrySampleValue(x: x, y: y, z: z, value: out var value) && ((value < 0f) != inside));
        }
        // The second pass visits only the measured samples within one step of a sample the first closed, in slot order,
        // which is m_fineKeys' order. A closing turns an outside sample inside and lowers the values interpolated from
        // it, which only ever makes Sheet false where it was true, so a face none of whose corners closed reads as the
        // first pass read it: it alternated then and closed a corner or was refused, and is refused again. Every face
        // with a closed corner is visited from one of its corners, all within that step.
        using var revisit = new OwnedBuffer<int>(allocator: m_allocator, observer: m_observer);

        for (var pass = 0; (pass < 2); pass++) {
            if (pass > 0) {
                foreach (var _ in Revisit(closed: closing, into: revisit)) { yield return false; }
            }
            closing.Clear();

            var visits = ((pass == 0) ? m_fineKeys.Length : revisit.Length);

            for (var visit = 0; (visit < visits); visit++) {
                // A resume point before every CloseVisitsPerStep-th visit, which every visit's end reaches.
                if ((visit > 0) && ((visit % CloseVisitsPerStep) == 0)) { yield return false; }

                var sample = ((pass == 0) ? visit : revisit[visit]);
                var key = m_fineKeys[sample];

                var (x, y, z) = FineCoordinates(key: key);

                // Each of the sample's six neighbours lies in the closed box of a cell holding the sample, and a cell
                // outside MarkCells' mixed plane holds values of one sign there, the sample's: a sample no mixed cell
                // holds is a corner of no alternating face, and its neighbours are not read.
                if (!HeldByMixed(x: x, y: y, z: z, preceding: out var preceding)) { continue; }

                // The sample's six neighbours whose sign differs from its own, a bit each at 2 * axis + (1 for the step
                // up): a face alternates in sign only where both of the sample's neighbours on it differ from the
                // sample, so a face missing either is passed before any of its corners is read.
                var inside = (MeasuredValue(slot: sample) < 0f);
                var differs = 0;

                if ((preceding == 1) && Different(inside: inside, key: (key - 1), x: (x - 1), y: y, z: z)) { differs |= 1; }
                if (((x + 1) < fine[0]) && Different(inside: inside, key: (key + 1), x: (x + 1), y: y, z: z)) { differs |= 2; }
                if ((preceding == 4) && Different(key: (key - fine[0]), x: x, y: (y - 1), z: z, inside: inside)) { differs |= 4; }
                if (((y + 1) < fine[1]) && Different(key: (key + fine[0]), x: x, y: (y + 1), z: z, inside: inside)) { differs |= 8; }
                // Z alone cannot supply both differing neighbours.
                if (differs == 0) { continue; }
                var plane = (((long)fine[0]) * fine[1]);

                if ((preceding == 16) && Different(inside: inside, key: (key - plane), x: x, y: y, z: (z - 1))) { differs |= 16; }
                if (((z + 1) < fine[2]) && Different(inside: inside, key: (key + plane), x: x, y: y, z: (z + 1))) { differs |= 32; }
                // An alternating face needs differing neighbours on two distinct axes.
                if (((differs & 3) == 0) ? (((differs & 12) == 0) || ((differs & 48) == 0)) : ((differs & 60) == 0)) { continue; }

                // Each face the sample is a corner of, as the face's lowest corner shifted by (du, dv) on its two axes.
                for (var normal = 0; (normal < 3); normal++) {
                    var u = ((normal + 1) % 3);
                    var v = ((normal + 2) % 3);

                    for (var du = -1; (du <= 0); du++) {
                        for (var dv = -1; (dv <= 0); dv++) {
                            // The sample's neighbours on the face: a step up the axis where the face starts at the sample.
                            if (((differs & (1 << (((2 * u) + du) + 1))) == 0) || ((differs & (1 << (((2 * v) + dv) + 1))) == 0)) { continue; }
                            corner[0] = x;
                            corner[1] = y;
                            corner[2] = z;
                            corner[u] += du;
                            corner[v] += dv;

                            // The face's corners in order: (0, 0), (1, 0), (0, 1), (1, 1) along (u, v). A face is read
                            // only while its corners can still alternate in sign around it: the first two differ, the
                            // third matches the second and the fourth the first. Every measured corner visits the face
                            // with one outcome, so only the first measured corner in that order reads it.
                            var real = true;
                            var visitor = true;

                            for (var at = 0; ((at < 4) && real); at++) {
                                p[0] = corner[0];
                                p[1] = corner[1];
                                p[2] = corner[2];
                                p[u] += at & 1;
                                p[v] += (at >> 1);
                                if (!Within(at: p)) {
                                    real = false;
                                    break;
                                }
                                if (Coarse(at: p)) {
                                    keys[at] = -1;
                                    values[at] = ValueAt(x: (p[0] / factor.X), y: (p[1] / factor.Y), z: (p[2] / factor.Z));
                                } else {
                                    var (cx, cy, cz, lx, ly, lz) = FineCell(x: p[0], y: p[1], z: p[2]);
                                    var slot = FineSlot(cx: cx, cy: cy, cz: cz, lx: lx, ly: ly, lz: lz);

                                    if (slot < 0) {
                                        real = false;
                                        break;
                                    }
                                    keys[at] = Key(at: p);
                                    if (visitor) {
                                        visitor = false;
                                        if (keys[at] != key) {
                                            real = false;
                                            break;
                                        }
                                    }
                                    values[at] = MeasuredValue(slot: slot);
                                }
                                real &= (at switch {
                                    1 => ((values[1] < 0f) != (values[0] < 0f)),
                                    2 => ((values[2] < 0f) == (values[1] < 0f)),
                                    3 => ((values[3] < 0f) == (values[0] < 0f)),
                                    _ => true,
                                });
                            }
                            if (!real) { continue; }

                            // Inside on one diagonal, outside on the other.
                            var diagonal = (((values[0] < 0f) && (values[3] < 0f) && (values[1] >= 0f) && (values[2] >= 0f)) ? 0 :
                                (((values[1] < 0f) && (values[2] < 0f) && (values[0] >= 0f) && (values[3] >= 0f)) ? 1 : -1));

                            if (diagonal < 0) { continue; }

                            var (inA, inB, outA, outB) = ((diagonal == 0) ? (0, 3, 1, 2) : (1, 2, 0, 3));
                            var sheet = true;
                            // A taper can switch which sample holds it on the last line before the body.
                            // Both lines still have to cross twice. A thicker line nearby cannot undo
                            // an earlier closure, or it would separate this slit into two sheets.
                            var continuing = (((keys[inA] >= 0) && Closed(key: keys[inA])) || ((keys[inB] >= 0) && Closed(key: keys[inB])));

                            for (var which = 0; (which < 2); which++) {
                                var inner = ((which == 0) ? inA : inB);

                                p[0] = corner[0];
                                p[1] = corner[1];
                                p[2] = corner[2];
                                p[u] += inner & 1;
                                p[v] += (inner >> 1);
                                sheet &= Sheet(p, values[inner], thinner: false, out _, continuing);
                            }
                            if (!sheet) { continue; }

                            var (near, far) = ((values[outA] <= values[outB]) ? (outA, outB) : (outB, outA));
                            var chosen = ((keys[near] >= 0) ? near : far);

                            if (keys[chosen] < 0) { continue; }
                            chosenAt[0] = corner[0];
                            chosenAt[1] = corner[1];
                            chosenAt[2] = corner[2];
                            chosenAt[u] += chosen & 1;
                            chosenAt[v] += (chosen >> 1);
                            Close(depth: values[chosen], key: keys[chosen], slope: Neighbours(chosenAt, values[chosen]).Slope);
                        }
                    }
                }
            }
            if (closing.Count == 0) {
                break;
            }
            yield return false;
            closed = 0;
            foreach (var (key, value) in closing) {
                CloseSample(key: key, value: value);
                if (((++closed) % CloseVisitsPerStep) == 0) { yield return false; }
            }
        }
    }

    // The measured fine samples CloseSheetsSteps visits, or closes, between resume points: a visit reads up to a few
    // hundred fine signs about its sample.
    private const int CloseVisitsPerStep = 32;

    // Lists, ascending and once each, the slots of the measured fine samples within one fine step along every axis of a
    // sample closed: the samples CloseSheets' second slit pass visits.
    private IEnumerable<bool> Revisit(Dictionary<long, float> closed, OwnedBuffer<int> into) {
        var factor = m_factors;

        var (lastX, lastY, lastZ) = (((m_samplesX - 1) * factor.X), ((m_samplesY - 1) * factor.Y), ((m_samplesZ - 1) * factor.Z));

        into.Resize(clear: false, length: 0, preserve: false);
        var visited = 0;

        foreach (var key in closed.Keys) {
            if ((++visited % CloseVisitsPerStep) == 0) { yield return false; }
            var (x, y, z) = FineCoordinates(key: key);

            for (var nz = Math.Max(val1: 0, val2: (z - 1)); (nz <= Math.Min(val1: lastZ, val2: (z + 1))); nz++) {
                for (var ny = Math.Max(val1: 0, val2: (y - 1)); (ny <= Math.Min(val1: lastY, val2: (y + 1))); ny++) {
                    for (var nx = Math.Max(val1: 0, val2: (x - 1)); (nx <= Math.Min(val1: lastX, val2: (x + 1))); nx++) {
                        if (((nx % factor.X) == 0) && ((ny % factor.Y) == 0) && ((nz % factor.Z) == 0)) { continue; }
                        if (FineSlot(x: nx, y: ny, z: nz) is var slot and >= 0) { into.Add(item: slot); }
                    }
                }
            }
        }

        var slots = into.GetSpan();

        slots.Sort();
        into.Resize(length: SpanDistinct.Sorted(sorted: slots), clear: false);
    }
    // Whether the sample a fine key names reads the value of a sheet closed at the fine spacing (CloseSheets).
    private bool Closed(long key) {
        if (m_closedCount == 0) { return false; }

        var (x, y, z) = FineCoordinates(key: key);

        return ((FineSlot(x: x, y: y, z: z) is var slot and >= 0) && !float.IsNaN(f: m_closedValues[slot]));
    }
    // Closes a measured fine sample at a value, unless it is closed already.
    private void CloseSample(long key, float value) {
        var (x, y, z) = FineCoordinates(key: key);
        var slot = FineSlot(x: x, y: y, z: z);

        // A line across a long step can see a thin sheet even on the outside face of a much shorter axis.
        // Turning an outside sample there inside would require a quad with two cells beyond the lattice.
        if ((m_fineValues[slot] >= 0f) && ((x == 0) || (y == 0) || (z == 0) ||
            (x == ((m_samplesX - 1) * m_factors.X)) || (y == ((m_samplesY - 1) * m_factors.Y)) ||
            (z == ((m_samplesZ - 1) * m_factors.Z)))) { return; }

        if (m_closedValues.Length != m_fineValues.Length) {
            m_closedValues.Resize(m_fineValues.Length);
            m_closedValues.GetSpan().Fill(value: float.NaN);
        }
        if (!float.IsNaN(f: m_closedValues[slot])) { return; }
        m_closedValues[slot] = value;
        m_closedCount++;
        ForgetSigns(x: x, y: y, z: z);
        // A closed sample changes the values its cells' fine samples read, so a fine crossing may lie in each.
        if (m_cellMarks.Length != 0) { MarkHolders(plane: CellPlane(plane: MixedPlane), x: x, y: y, z: z); }
    }
    // The thickness, in steps, of the run of one sample `value` between `before` and `after` of the other sign along a
    // line, as the line's values interpolate its two crossings.
    private static float RunThickness(float before, float value, float after) {
        var middle = MathF.Abs(x: value);

        return ((middle / (MathF.Abs(x: before) + middle)) + (middle / (middle + MathF.Abs(x: after))));
    }
    // Every sign-changing lattice edge the contour places a vertex by: the edges of each crossed cell that contours whole,
    // a coarse cell long, and the fine edges of each crossed fine cell of a refined cell. A crossing's gradient is measured
    // where the edge crosses the surface, since its corners' gradients, inside a solid near a sharp edge, point to the
    // nearer face beyond the edge and tilt the vertex's tangent planes into a chamfer.
    // Fills the crossing keys and crossed fine cells, as steps (a resume point every CrossingWorkPerStep fine cells,
    // inside a refined cell's walk between its fine cells' rows too, and through the keys' sort): the walk
    // of every cell a crossing may lie in, in index order, then the keys sorted and made distinct.
    private IEnumerable<bool> CrossingEdgesSteps() {
        // Only the boundaries between coarse cells need a later sort to remove shared fine edges.
        m_crossingKeys.Resize(clear: false, length: 0, preserve: false);
        m_crossedFineCells.Resize(clear: false, length: 0, preserve: false);
        m_crossedCoarseCells.Resize(clear: false, length: 0, preserve: false);

        foreach (var _ in SelectCrossings()) { yield return false; }
        // Every crossed cell now carries its final sign mask. The contour can read the
        // occasional neighbouring corner directly when a face is ambiguous. Retire the
        // two full-volume bit planes before sorting and issuing the gradient rows.
        m_signBlocks.Free();
        m_cacheFineSigns = false;
        m_signKnown.Free();
        m_signInside.Free();
        foreach (var _ in SdfDualContouring.SortEdges(allocator: m_allocator, observer: m_observer, values: m_crossingKeys)) { yield return false; }
        m_crossingKeys.Resize(length: SpanDistinct.Sorted(sorted: m_crossingKeys.GetSpan()), clear: false);
    }
    // The key count prices extraction. Buy the answers only once that work has room. A contour
    // without a surface pass reads linear crossings and needs no answer storage at all.
    private IEnumerable<bool> PrepareCrossingAnswers() {
        if (m_crossingAnswersReady) { yield break; }
        foreach (var _ in Initialize(m_crossingData, m_crossingKeys.Length)) { yield return false; }
        for (var index = 0; ((m_closedCount > 0) && (index < m_crossingKeys.Length)); index++) {
            var (start, axis, length) = CrossingEdge(key: m_crossingKeys[index]);
            m_crossingData[index].Closed = (Closed(key: start) || Closed(key: EdgeEnd(axis: axis, length: length, start: start)));
            if (((index + 1) % CrossingWorkPerStep) == 0) { yield return false; }
        }
        m_crossingAnswersReady = true;
    }

    // A mixed cell of unknown sign can still turn out to have no crossing. That
    // overestimate leaves room for every possible owner in ExtractRefined.
    private bool m_mayMerge;

    private IEnumerable<bool> SelectCrossings() {
        m_mayMerge = false;
        var capacity = CrossingCapacity;
        using var keys = ((capacity == 0) ? null : OwnedBuffer<long>.OfLength(allocator: m_allocator, clear: false, length: capacity, observer: m_observer));
        using var signs = ((capacity == 0) ? null : OwnedBuffer<uint>.OfLength(allocator: m_allocator, clear: false, length: capacity, observer: m_observer));
        var batch = ((capacity == 0) ? null : new CrossingBatch(queue: Geometry!, keys: keys!, signs: signs!));
        using var window = (m_cacheFineSigns ? null : OwnedBuffer<long>.OfLength(allocator: m_allocator, length: CrossingWindow(factors: m_factors), clear: true, observer: m_observer));
        var words = CellPlane(plane: CrossedPlane).Length;
        var listed = 0;
        var work = 0;

        // In index order, each cell a crossing may lie in (MarkCells): a refined cell whose fine samples may change sign,
        // and any other cell whose corners do.
        for (var at = 0; (at < words); at++) {
            for (var walk = CrossingCells(at: at); (walk != 0UL); walk &= (walk - 1UL)) {
                var bit = BitOperations.TrailingZeroCount(value: walk);

                if ((CellPlane(plane: RefinedPlane)[at] & (1UL << bit)) == 0UL) {
                    if (batch is { Available: 0 }) {
                        foreach (var _ in batch.Flush(lattice: this)) { yield return false; }
                    }
                    CrossCoarseCell(at: at, batch: batch, bit: bit);
                    work++;
                } else {
                    // Visit only occupied block planes and rows. Fine Z still precedes
                    // block Y, so each packet sees the original z, y, x cell order.
                    var blocks = m_signBlocks[listed++];
                    var measured = m_measured[blocks.Index];

                    if (!m_mayMerge && (blocks.Mixed != 0) && (!measured || (StrideOf(cell: blocks.Index) != SdfLatticeAxes.One))) { m_mayMerge = true; }
                    var size = (m_factors / blocks.Side);

                    var (x, y, z, _) = CellAt(at: at, bit: bit);
                    var block = ((m_cellBlocks.Length == 0) ? -1 : m_cellBlocks[blocks.Index]);

                    work++;
                    for (var planes = blocks.Mixed; (planes != 0);) {
                        var bz = (BitOperations.TrailingZeroCount(value: planes) / (MostSignBlocks * MostSignBlocks));
                        var planeShift = SignBlockBit(x: 0, y: 0, z: bz);
                        var plane = (planes >> planeShift) & SignBlockPlane;

                        planes &= ~(SignBlockPlane << planeShift);
                        for (var lz = (bz * size.Z); (lz < ((bz + 1) * size.Z)); lz++) {
                            for (var rows = plane; (rows != 0);) {
                                var by = (BitOperations.TrailingZeroCount(value: rows) / MostSignBlocks);
                                var rowShift = SignBlockBit(x: 0, y: by, z: 0);
                                var columns = (rows >> rowShift) & SignBlockRow;

                                rows &= ~(SignBlockRow << rowShift);
                                for (var ly = (by * size.Y); (ly < ((by + 1) * size.Y)); ly++) {
                                    if ((batch is not null) && (batch.Available < m_factors.X)) {
                                        foreach (var _ in batch.Flush(lattice: this)) { yield return false; }
                                    }
                                    var visited = CrossFineRow(x: x, y: y, z: z, localY: ly, localZ: lz, columns: columns, width: size.X, block: block, measured: measured, batch: batch, window: window);

                                    if (!measured) { RingCellsVisited += visited; }
                                    work += (visited + 1);
                                    if (work >= CrossingWorkPerStep) {
                                        work = 0;
                                        yield return false;
                                    }
                                }
                            }
                        }
                    }
                }
                if (work >= CrossingWorkPerStep) {
                    work = 0;
                    yield return false;
                }
            }
            if ((++work) >= CrossingWorkPerStep) {
                work = 0;
                yield return false;
            }
        }
        if (batch is { Count: > 0 }) {
            foreach (var _ in batch.Flush(lattice: this)) { yield return false; }
        }
    }
    // The cells of a word of the cell planes a crossing may lie in: a refined cell whose fine samples may change sign, and
    // any other cell whose corners do.
    private ulong CrossingCells(int at) {
        var (crossed, refined, mixed) = (CellPlane(plane: CrossedPlane)[at], CellPlane(plane: RefinedPlane)[at], CellPlane(plane: MixedPlane)[at]);

        return (crossed & ~refined) | (mixed & refined);
    }
    // The coarse cell of a word of the cell planes and its bit there.
    private (int X, int Y, int Z, int Row) CellAt(int at, int bit) {
        var cellsY = (m_samplesY - 1);
        var row = (at / m_cellRowWords);

        return ((((at - (row * m_cellRowWords)) << 6) + bit), (row % cellsY), (row / cellsY), row);
    }
    // One run of at most 64 consecutive X samples. MarkCells already wrote measured signs.
    // Between sheet closure and contouring the crossing walk has the planes to itself,
    // so it can fill the missing signs one word at a time without atomic publication.
    private ulong CrossingSigns(long key, int count, int x, int y, int z, int lx, int ly, int lz, int block) {
        var word = (((int)key) >> 6);
        var shift = ((int)key) & 63;
        var split = ((shift + count) > 64);
        var known = (m_signKnown[word] >> shift);
        var signs = (m_signInside[word] >> shift);

        if (split) {
            known |= (m_signKnown[(word + 1)] << (64 - shift));
            signs |= (m_signInside[(word + 1)] << (64 - shift));
        }
        var missing = count.LowMask<ulong>() & ~known;

        if (missing == 0) { return signs; }
        var interior = ((ly > 0) && (ly < m_factors.Y) && (lz > 0) && (lz < m_factors.Z));

        for (var rest = missing; (rest != 0); rest &= (rest - 1)) {
            var i = BitOperations.TrailingZeroCount(value: rest);
            var value = ((interior && ((lx + i) > 0) && ((lx + i) < m_factors.X))
                ? InteriorValue(block: block, lx: (lx + i), ly: ly, lz: lz, x: (x + i), y: y, z: z) : FineValue(x: (x + i), y: y, z: z));

            if (value < 0f) { signs |= (1UL << i); }
        }
        m_signInside[word] |= (signs << shift);
        m_signKnown[word] |= (missing << shift);
        if (split) {
            m_signInside[(word + 1)] |= (signs >> (64 - shift));
            m_signKnown[(word + 1)] |= (missing >> (64 - shift));
        }
        return signs;
    }
    // A sign read between rows is stable from CloseSheets until the crossing walk
    // finishes. Store its complete fine key so disjoint visits, packet suspensions
    // and wrapping a large row can only evict a sign, never alias it.
    private int WindowFace(OwnedBuffer<long> window, long key, int fx, int fy, int fz, int localX, int localY, int localZ, int block) {
        var width = (m_factors.X + 1);
        var plane = (width * (m_factors.Y + 1));
        var at = (localX + (width * localY));
        var low = (at + ((localZ & 1) * plane));
        var high = (at + ((1 - (localZ & 1)) * plane));
        var dy = ((long)m_fineRowLength);
        var dz = (dy * m_fineColumnLength);

        return Sign(corner: key, slot: low, y: fy, z: fz) | (Sign(corner: (key + dy), slot: (low + width), y: (fy + 1), z: fz) << 2) |
            (Sign(corner: (key + dz), slot: high, y: fy, z: (fz + 1)) << 4) | (Sign(corner: ((key + dy) + dz), slot: (high + width), y: (fy + 1), z: (fz + 1)) << 6);

        int Sign(int slot, long corner, int y, int z) {
            ref var saved = ref window[slot & 32767];
            var stamp = (corner + 1);

            if (saved == stamp) { return 0; }
            if (saved == -stamp) { return 1; }
            var ly = (localY + (y - fy));
            var lz = (localZ + (z - fz));
            var interior = ((localX > 0) && (localX < m_factors.X) && (ly > 0) && (ly < m_factors.Y) && (lz > 0) && (lz < m_factors.Z));
            var inside = ((interior ? InteriorValue(block: block, lx: localX, ly: ly, lz: lz, x: fx, y: y, z: z) : FineValue(x: fx, y: y, z: z)) < 0);

            saved = (inside ? -stamp : stamp);
            return (inside ? 1 : 0);
        }
    }
    // Only this cell can hold a strictly interior point. Use its grid directly,
    // preserving StrideCorners' order and the shared-face lookup for missing corners.
    private float InteriorValue(int block, int x, int y, int z, int lx, int ly, int lz) {
        if (block < 0) { return CoarseValue(x: x, y: y, z: z); }
        var slot = ReadSlot(block: block, lx: lx, ly: ly, lz: lz);

        if (slot >= 0) { return MeasuredValue(slot: slot); }
        var stride = StrideAt(block: block, lx: lx, ly: ly, lz: lz);

        if (stride == SdfLatticeAxes.One) { return CoarseValue(x: x, y: y, z: z); }

        var (bx, by, bz) = (lx & -stride.X, ly & -stride.Y, lz & -stride.Z);
        var u = (((float)(lx - bx)) / stride.X);
        var v = (((float)(ly - by)) / stride.Y);
        var w = (((float)(lz - bz)) / stride.Z);
        var sum = 0f;

        for (var i = 0; (i < 8); i++) {
            var weight = CornerWeight(corner: i, u: u, v: v, w: w);

            if (weight == 0f) { continue; }
            var ix = (bx + (((i & 1) == 0) ? 0 : stride.X));
            var iy = (by + (((i & 2) == 0) ? 0 : stride.Y));
            var iz = (bz + (((i & 4) == 0) ? 0 : stride.Z));
            var at = ReadSlot(block: block, lx: ix, ly: iy, lz: iz);

            if (at >= 0) { sum += (weight * MeasuredValue(slot: at)); } else {
                var (gx, gy, gz) = (((x - lx) + ix), ((y - ly) + iy), ((z - lz) + iz));
                sum += (weight * (TrySampleValue(x: gx, y: gy, z: gz, value: out var measured) ? measured : CoarseValue(x: gx, y: gy, z: gz)));
            }
        }
        return sum;
    }
    // On a uniform grid a crossing makes every cell touching it mixed. Let the high-side cell
    // own it just as inside a fine block. At mixed resolutions a neighbour can use a different
    // stride, so retain every boundary and let the shared sort coalesce equal keys.
    private void CrossCoarseCell(int at, int bit, CrossingBatch? batch) {
        var (x, y, z, row) = CellAt(at: at, bit: bit);
        int Face(int cx) => ((ValueAt(x: cx, y: y, z: z) < 0) ? 1 : 0) | ((ValueAt(x: cx, y: (y + 1), z: z) < 0) ? 4 : 0) |
            ((ValueAt(x: cx, y: y, z: (z + 1)) < 0) ? 16 : 0) | ((ValueAt(x: cx, y: (y + 1), z: (z + 1)) < 0) ? 64 : 0);
        var high = ((m_factors != SdfLatticeAxes.One) ? 7 :
            ((x == (m_samplesX - 2)) ? 1 : 0) | ((y == (m_samplesY - 2)) ? 2 : 0) | ((z == (m_samplesZ - 2)) ? 4 : 0));
        var input = CrossingInput(left: Face(cx: x), right: Face(cx: (x + 1)), high: high);
        var cell = (x + ((m_samplesX - 1) * row));

        if (batch is not null) {
            batch.Append(input: input, key: ~cell);
            return;
        }
        var answer = CrossingsOf(input: input);

        if (answer != AnsweredCell) { AddCoarseCrossing(cell: cell, origin: FineKey(x: (x * m_factors.X), y: (y * m_factors.Y), z: (z * m_factors.Z)), answer: answer); }
    }
    // Each marked run of X blocks shares its sample rows. A transition ring can
    // trim interior spans, but its outer faces can read another holder's values.
    private int CrossFineRow(int x, int y, int z, int localY, int localZ, ulong columns, int width, int block,
        bool measured, CrossingBatch? batch, OwnedBuffer<long>? window) {
        var factor = m_factors;
        var walked = 0;
        var fy = ((y * factor.Y) + localY);
        var fz = ((z * factor.Z) + localZ);
        var first = (x * factor.X);
        var end = (first + factor.X);
        var highFace = (((localY + 1) == factor.Y) ? 2 : 0) | (((localZ + 1) == factor.Z) ? 4 : 0);
        var trim = (!measured && m_finiteValues && (factor.X >= 8) && (localZ > 0) && ((localZ + 1) < factor.Z) &&
            (localY > 0) && ((localY + 1) < factor.Y));

        var (low, high) = (trim ? RingSpan(localY: localY, localZ: localZ, x: x, y: y, z: z) : (0, factor.X));
        while (columns != 0) {
            var left = BitOperations.TrailingZeroCount(value: columns);
            var right = (left + BitOperations.TrailingZeroCount(value: ~(columns >> left)));

            columns &= ~right.LowMask<ulong>();
            var start = (first + (left * width));
            var stop = (first + (right * width));

            if ((low == 0) && (high == factor.X)) { Visit(start: start, stop: stop); continue; }
            if (start == first) { Visit(start: first, stop: (first + 1)); }
            Visit(start: Math.Max(val1: start, val2: (first + Math.Max(val1: 1, val2: low))), stop: Math.Min(val1: stop, val2: (first + Math.Min(val1: (factor.X - 1), val2: high))));
            if (stop == end) { Visit(start: (end - 1), stop: end); }
        }
        return walked;

        void Visit(int start, int stop) {
            if (start >= stop) { return; }
            walked += (stop - start);
            var key = FineKey(x: start, y: fy, z: fz);

            if (window is not null) {
                var left = WindowFace(block: block, fx: start, fy: fy, fz: fz, key: key, localX: (start - first), localY: localY, localZ: localZ, window: window);

                for (var fx = start; (fx < stop); fx++, key++) {
                    var right = WindowFace(block: block, fx: (fx + 1), fy: fy, fz: fz, key: (key + 1), localX: ((fx + 1) - first), localY: localY, localZ: localZ, window: window);

                    if ((left != right) || (left is not (0 or 0x55))) { Emit(fx: fx, key: key, left: left, right: right); }
                    left = right;
                }
                return;
            }

            // Four rows give the eight signs for up to 63 cells. Reject only cells
            // with every corner outside or every corner inside. Mixed cells still
            // require a mask even when every edge belongs to a neighbour.
            var dy = ((long)m_fineRowLength);
            var dz = (dy * m_fineColumnLength);

            while (start < stop) {
                var count = Math.Min(val1: 63, val2: (stop - start));
                var lx = (start - first);
                var a = CrossingSigns(block: block, count: (count + 1), key: key, lx: lx, ly: localY, lz: localZ, x: start, y: fy, z: fz);
                var b = CrossingSigns(block: block, count: (count + 1), key: (key + dy), lx: lx, ly: (localY + 1), lz: localZ, x: start, y: (fy + 1), z: fz);
                var c = CrossingSigns(block: block, count: (count + 1), key: (key + dz), lx: lx, ly: localY, lz: (localZ + 1), x: start, y: fy, z: (fz + 1));
                var d = CrossingSigns(block: block, count: (count + 1), key: ((key + dy) + dz), lx: lx, ly: (localY + 1), lz: (localZ + 1), x: start, y: (fy + 1), z: (fz + 1));
                var any = a | b | c | d;
                var all = a & b & c & d;
                var mixed = (any | (any >> 1)) & ~(all & (all >> 1)) & count.LowMask<ulong>();

                for (; (mixed != 0); mixed &= (mixed - 1)) {
                    var i = BitOperations.TrailingZeroCount(value: mixed);
                    var mask = ((int)(((a >> i) & 3) | (((b >> i) & 3) << 2) | (((c >> i) & 3) << 4) | (((d >> i) & 3) << 6)));

                    Emit(fx: (start + i), key: (key + i), left: mask & 0x55, right: (mask >> 1) & 0x55);
                }
                start += count;
                key += count;
            }
        }
        void Emit(long key, int fx, int left, int right) {
            var input = CrossingInput(high: highFace | (((fx + 1) == end) ? 1 : 0), left: left, right: right);

            if (batch is not null) { batch.Append(input: input, key: key); } else { AddFineCrossing(origin: key, answer: CrossingsOf(input: input)); }
        }
    }
    // Each line of interior samples in a transition ring reads its coarse cell's trilinear field.
    // The minimum and maximum of the four lines at each X face interpolate to bounds on every line
    // along the row. Keep the interval where those bounds straddle zero, conservatively widened for
    // single-precision weights and accumulation. The shell and the visited interval still read the
    // ordinary signs. Work is one bound per YZ row plus its surface and the six outer faces.
    private (int First, int End) RingSpan(int x, int y, int z, int localY, int localZ) {
        var factor = m_factors;
        var low = Face(i: x);
        var high = Face(i: (x + 1));
        var largest = Vector4.Max(value1: Vector4.Abs(value: low), value2: Vector4.Abs(value: high));
        // 32 single-precision epsilons cover both sets of weights, the products and eight-term sum.
        var error = ((4e-6f * Max(f: largest)) + 1e-36f);
        var v = (new Vector4(w: (localY + 1), x: localY, y: (localY + 1), z: localY) / factor.Y);
        var w = (new Vector4(w: (localZ + 1), x: localZ, y: localZ, z: (localZ + 1)) / factor.Z);
        var a = Lines(f: low);
        var b = Lines(f: high);

        var (aMin, aMax, bMin, bMax) = (-Max(f: -a), Max(f: a), -Max(f: -b), Max(f: b));
        return (Clear(farMax: bMax, farMin: bMin, max: aMax, min: aMin), (factor.X - Clear(farMax: aMax, farMin: aMin, max: bMax, min: bMin)));

        Vector4 Face(int i) => new(x: ValueAt(x: i, y: y, z: z), y: ValueAt(x: i, y: (y + 1), z: z), z: ValueAt(x: i, y: y, z: (z + 1)), w: ValueAt(x: i, y: (y + 1), z: (z + 1)));
        static float Max(Vector4 f) => MathF.Max(x: MathF.Max(x: f.X, y: f.Y), y: MathF.Max(x: f.Z, y: f.W));
        Vector4 Lines(Vector4 f) => (((((Vector4.One - v) * f.X) + (v * f.Y)) * (Vector4.One - w))
            + ((((Vector4.One - v) * f.Z) + (v * f.W)) * w));
        int Clear(float min, float max, float farMin, float farMax) {
            if (min > error) { return Prefix(far: farMin, near: min); }
            if (max < -error) { return Prefix(far: -farMax, near: -max); }
            return 0;
        }
        int Prefix(float near, float far) {
            if (far > error) { return factor.X; }
            // Keep a cell touching the threshold, including an exact zero at a lattice sample.
            return Math.Max(val1: 0, val2: (((int)((factor.X * (((double)near) - error)) / (((double)near) - far))) - 1));
        }
    }
    // A crossing edge's key: its start sample's fine key, its axis and whether it is a coarse cell long.
    private static long CrossingKey(long start, int axis, int length) => ((((start * 3L) + axis) * 2L) + ((length > 1) ? 1L : 0L));
    private (long Start, int Axis, int Length) CrossingEdge(long key) {
        var axis = ((int)((key / 2L) % 3L));

        return ((key / 6L), axis, (((key & 1L) == 1L) ? m_factors[axis] : 1));
    }
    // Each incident cell and its crease neighbours ask for the same edge. Keep its row in a
    // half-full table, comparing against the original sorted 64-bit keys. A row plus one leaves
    // zero for an empty slot. A long cluster falls back to the sorted keys on both hits and misses.
    private static int CrossingSlot(ReadOnlySpan<long> keys, ReadOnlySpan<int> slots, long key) {
        var hash = (InvertibleBitMix.Mix64(value: ((ulong)key)) >> 32);
        var slot = ((int)((hash * ((uint)slots.Length)) >> 32));

        for (var probe = 0; (probe < 8); probe++) {
            var row = (slots[slot] - 1);

            if ((row < 0) || (keys[row] == key)) { return slot; }
            if (++slot == slots.Length) { slot = 0; }
        }
        return -1;
    }
    private int CrossingIndex(long key, OwnedBuffer<int>? index) {
        var keys = m_crossingKeys.GetSpan();

        if (index is not null) {
            var slots = index.GetSpan();
            var slot = CrossingSlot(key: key, keys: keys, slots: slots);

            if (slot >= 0) { return (slots[slot] - 1); }
        }
        var row = keys.BinarySearch(comparable: key);

        return ((row < 0) ? -1 : row);
    }
    private void IndexCrossings(Span<int> slots, int first, int stop) {
        var keys = m_crossingKeys.GetSpan();

        for (var row = first; (row < stop); row++) {
            var slot = CrossingSlot(keys: keys, slots: slots, key: keys[row]);

            if (slot >= 0) { slots[slot] = (row + 1); }
        }
    }
    // A synthetic edge keeps the zero of the lattice the contour connects.
    private float LinearCrossing(int x, int y, int z, int axis, int length) {
        var va = FineValue(x: x, y: y, z: z);
        var vb = FineValue(x: (x + ((axis == 0) ? length : 0)), y: (y + ((axis == 1) ? length : 0)), z: (z + ((axis == 2) ? length : 0)));
        var denominator = (va - vb);

        return ((denominator == 0f) ? 0.5f : Math.Clamp(max: 1f, min: 0f, value: (va / denominator)));
    }

    /// <summary>Extracts the lattice's surface: at the fine spacing in the cells <see cref="Refine"/> refined, and at
    /// the lattice's own everywhere else, with its feature vertices marked (<see cref="SdfContour.Features"/>). A piece
    /// of the surface apart from the rest, under two lattice cells across and a hundredth of the largest piece's quads,
    /// is dropped: the specks a sheet leaves where it thins below the fine spacing.</summary>
    /// <returns>The surface; empty when no lattice edge changes sign.</returns>
    /// <param name="products">The transient planes' owner, or null for a managed contour. Every plane is a counted
    /// memory slice, and remains readable only while this scope stands.</param>
    /// <param name="helpersIdle">Whether other threads would help the contour's steps beside the caller now
    /// (piece merging, the facing tests and the diagonal choice), asked before each, or
    /// <see langword="null"/> to ask whether the runtime's thread pool has work queued (<see cref="PoolFork.Idle"/>); the
    /// surface is the same whatever it answers.</param>
    /// <param name="diagnostic">An optional map to receive the surface of the air this contour closes.</param>
    /// <exception cref="InvalidOperationException">A second round of fine samples is still to choose
    /// (<see cref="RefineNear"/>).</exception>
    public SdfContour Contour(RentedScope? products = null, Func<bool>? helpersIdle = null, SdfRefinementMap? diagnostic = null) {
        RequireSynchronousGeometry(operation: nameof(BeginContour));
        using var run = BeginContour(diagnostic: diagnostic, helpersIdle: helpersIdle, products: products);

        while (!run.Advance(budget: WorkBudget.Unbounded)) { }

        return run.Take();
    }
    /// <summary>Begins extracting the lattice's surface (<see cref="Contour"/>) as resumable work: each
    /// <see cref="SdfContourExtraction.Advance"/> runs it until it ends or its budget is spent at a resume point, and
    /// <see cref="SdfContourExtraction.Take"/> then returns the contour <see cref="Contour"/> returns, bit for bit, whatever
    /// budgets cut the run and whichever threads run its calls. Nothing runs until the first call, which throws what
    /// <see cref="Contour"/> throws. The lattice must stand unchanged until the run ends or is disposed.</summary>
    /// <param name="products">The transient planes' owner, or null for a managed contour. Every plane is a counted
    /// memory slice, and remains readable only while this scope stands.</param>
    /// <param name="helpersIdle">Whether other threads would help the contour's forks beside the caller now, asked before
    /// each, or <see langword="null"/> for <see cref="PoolFork.Idle"/>; the surface is the same whatever it answers.</param>
    /// <param name="diagnostic">An optional map to receive the surface of the air this contour closes.</param>
    /// <returns>The run, which the caller disposes.</returns>
    public SdfContourExtraction BeginContour(RentedScope? products = null, Func<bool>? helpersIdle = null, SdfRefinementMap? diagnostic = null) {
        var contour = new StrongBox<SdfContour?>();

        return new SdfContourExtraction(contour: contour, phase: () => m_contourPhase, steps: ContourSteps(contour: contour, diagnostic: diagnostic, helpersIdle: helpersIdle, products: products)) { Geometry = Geometry };
    }

    // The phase of its contour the lattice's steps run, for a run that names where its longest stretch fell
    // (SdfContourExtraction.LongestPhase); a diagnostic the contour never reads.
    private string? m_contourPhase;

    // The quads the materials pass reads before a resume point, a lookup or two each.
    private const int ResumeQuads = 256;

    // The contour's steps (BeginContour): the crossings' preparation where the surface rows have not already made it, the
    // extraction's (SdfDualContouring), the quads' materials, the specks' removal and the diagonals' choice, yielding at
    // each resume point, and the contour left in `contour` once they end.
    private IEnumerable<bool> ContourSteps(StrongBox<SdfContour?> contour, RentedScope? products, Func<bool>? helpersIdle, SdfRefinementMap? diagnostic) {
        foreach (var _ in PrepareCrossingsSteps()) { yield return false; }

        var extracted = new StrongBox<SdfSurface?>();
        var mixedResolution = ((m_factors != SdfLatticeAxes.One) || (m_closingBlocks is not null));
        // Allocate only after the bake has admitted the contour. Short lists fit a few cache lines
        // and use binary search directly, as does a list too large for a single index.
        var crossings = CrossingEdgeCount;

        using (var index = (((crossings >= 64) && (crossings <= (int.MaxValue / 2)))
            ? new OwnedBuffer<int>(m_allocator, m_observer, capacity: (2 * crossings)) : null)) {
            if (index is not null) {
                m_contourPhase = "crossing-index";
                foreach (var _ in Initialize(index, (2 * crossings))) { yield return false; }
                for (var first = 0; (first < crossings); first += CrossingWorkPerStep) {
                    IndexCrossings(slots: index.GetSpan(), first: first, stop: Math.Min(val1: (first + CrossingWorkPerStep), val2: crossings));
                    yield return false;
                }
            }

            var grid = new Lattice(crossingIndex: index, owner: this);
            var extraction = (mixedResolution
                ? SdfDualContouring.ExtractRefined(extracted: extracted, grid: grid, helpersIdle: helpersIdle, products: products)
                : SdfDualContouring.Extract(extracted: extracted, grid: grid, helpersIdle: helpersIdle, products: products));

            m_contourPhase = (mixedResolution ? "extract-refined" : "extract");
            foreach (var _ in extraction) { yield return false; }
        }

        var surface = extracted.Value!;

        if (diagnostic is not null) { diagnostic.ContourVertices = surface.VertexCount; }
        var materials = RentedScope.Allocate<int>(scope: products, length: surface.QuadCount);

        m_contourPhase = "materials";
        for (var start = 0; (start < materials.Length); start += ResumeQuads) {
            var end = Math.Min(val1: materials.Length, val2: (start + ResumeQuads));

            for (var quad = start; (quad < end); quad++) {
                materials.Span[quad] = MaterialAt(key: surface.QuadCorners.Span[quad]);
            }
            yield return false;
        }

        var normals = surface.Normals;
        var positions = surface.Positions;
        var kept = new StrongBox<(Memory<int> Quads, Memory<int> Materials, Memory<sbyte> Axes)>();

        m_contourPhase = "specks";
        foreach (var _ in WithoutSpecks(axes: surface.QuadAxes, diagnostic: diagnostic, kept: kept, materials: materials, positions: positions, quads: surface.Quads)) { yield return false; }

        var (quads, keptMaterials, axes) = kept.Value;
        var built = new SdfContour(
            Normals: normals,
            Positions: positions,
            QuadMaterials: keptMaterials,
            Quads: quads
        ) {
            Beside = surface.Beside,
            Features = surface.Features,
            Patches = surface.Patches,
            Products = products,
            QuadAxes = axes,
            Solved = surface.Solved,
        };

        m_contourPhase = "diagonals";
        foreach (var _ in DiagonalSteps(allocator: m_allocator, contour: built, helpersIdle: helpersIdle, welded: false, workspace: m_observer)) { yield return false; }

        contour.Value = built;
    }

    // Edges are undirected and locally sparse. Keep one list at the lower endpoint and append at most
    // one entry per offered edge. Each new claim visits only incident edges and never grows a hash table.
    private sealed class DiagonalClaims : IDisposable {
        private readonly OwnedBuffer<int> m_heads;
        private readonly OwnedBuffer<(int Other, int Next, int Owner)> m_edges;

        public DiagonalClaims(int vertices, int offers, IAllocator? allocator, IAllocationObserver? observer) {
            m_heads = OwnedBuffer<int>.OfLength(allocator: allocator, clear: false, length: vertices, observer: observer);
            try { m_edges = new(allocator: allocator, capacity: offers, observer: observer); } catch { m_heads.Dispose(); throw; }
        }

        public IEnumerable<bool> Initialize() {
            for (var at = 0; (at < m_heads.Length); at += 4096) {
                m_heads.AsSpan(start: at, length: Math.Min(val1: (m_heads.Length - at), val2: 4096)).Fill(value: -1);
                yield return false;
            }
        }
        public bool Take(int a, int b, int owner, out int entry) {
            if (b < a) { (a, b) = (b, a); }
            var head = m_heads[a];

            for (entry = head; (entry >= 0); entry = m_edges[entry].Next) {
                if (m_edges[entry].Other == b) { return false; }
            }
            entry = m_edges.Length;
            m_edges.Add(item: (b, head, owner));
            m_heads[a] = entry;
            return true;
        }
        public int Owner(int entry) => m_edges[entry].Owner;
        public void Assign(int entry, int owner) => m_edges[entry].Owner = owner;
        public void Dispose() {
            m_heads.Dispose();
            m_edges.Dispose();
        }
    }

    // Diagonal decisions read only this quad and the immutable vertex attributes. Their order feeds the
    // subsequent edge claims, which start only after the last decision is visible.
    private const int DiagonalChunk = 128;

    internal static void SelectDiagonals(SdfContour contour, IAllocationObserver? workspace = null, IAllocator? allocator = null, Func<bool>? helpersIdle = null, bool welded = false) {
        foreach (var _ in DiagonalSteps(allocator: allocator, contour: contour, helpersIdle: helpersIdle, welded: welded, workspace: workspace)) { }
    }
    internal static IEnumerable<bool> DiagonalSteps(SdfContour contour, IAllocationObserver? workspace, IAllocator? allocator, Func<bool>? helpersIdle, bool welded) {
        var quads = contour.Quads;

        // A quad's split reads only the vertices and writes only its own four slots, so the quads split in runs on other
        // threads (while helpersIdle allows) exactly as one after another would.
        void Split(int start, int end) {
            var span = quads.Span;
            var axes = contour.QuadAxes.Span;
            var features = contour.Features.Span;
            var normals = contour.Normals.Span;
            var patches = contour.Patches.Span;
            var positions = contour.Positions.Span;

            for (var quad = start; (quad < end); quad++) {
                var at = (4 * quad);

                if ((span[(at + 2)] != span[(at + 3)]) && !SplitsAlongFirstDiagonal(axis: ((quad < axes.Length) ? axes[quad] : ((sbyte)0)), features: features, normals: normals, patches: patches, positions: positions, quad: span.Slice(length: 4, start: at))) {
                    (span[at], span[(at + 1)], span[(at + 2)], span[(at + 3)]) = (span[(at + 1)], span[(at + 2)], span[(at + 3)], span[at]);
                }
            }
        }

        for (var start = 0; (start < contour.QuadCount); start += DiagonalChunk) {
            Split(start: start, end: Math.Min(val1: contour.QuadCount, val2: (start + DiagonalChunk)));
            yield return false;
        }

        // A merged vertex stands for several cells, so two quads can hold one pair of vertices as opposite corners; split
        // along that pair both, they make an edge four triangles hold. Welds can also create shared diagonals, including
        // on vertices the field check never moved. Before welding, only a merged vertex can be such a corner.
        // After welding either quad can yield its diagonal. The alternate must face out and take no edge reserved
        // by a side or another quad's preferred split, including a quad the pass has yet to visit.
        var solved = contour.Solved;
        DiagonalClaims? taken = null;
        DiagonalClaims? reserved = null;
        var claimants = 0;



        // The set holds at most one entry per quad that can claim a diagonal, so it is sized once, not grown by doubling.
        for (var start = 0; (start < contour.QuadCount); start += ResumeQuads) {
            var end = Math.Min(val1: contour.QuadCount, val2: (start + ResumeQuads));

            for (var quad = start; (quad < end); quad++) {
                var at = (4 * quad);

                var (a, c, d) = (quads.Span[at], quads.Span[(at + 2)], quads.Span[(at + 3)]);

                if ((c != d) && (welded || ((a < solved.Length) && solved.Span[a]) || ((c < solved.Length) && solved.Span[c]))) { claimants++; }
            }
            yield return false;
        }
        bool Switch(int quad, DiagonalClaims claims) {
            var at = (4 * quad);
            var corners = quads.Span.Slice(length: 4, start: at);

            if ((quad < contour.QuadAxes.Length) && !SdfContourFacing.Splits(axis: contour.QuadAxes.Span[quad], patches: contour.Patches.Span, positions: contour.Positions.Span, quad: corners, normals: contour.Normals.Span).Second) { return false; }
            if (!(welded ? reserved! : claims).Take(a: corners[1], b: corners[3], owner: quad, entry: out _)) { return false; }

            (corners[0], corners[1], corners[2], corners[3]) = (corners[1], corners[2], corners[3], corners[0]);
            return true;
        }
        // The first competing welded diagonal needs the original edge census. No prior claimant can have
        // switched yet. Pause this claim while the census is built and resume it before the next claim.
        IEnumerable<bool> IndexEdges() {
            // Four sides, the initial diagonal and at most one replacement per claim.
            reserved = new DiagonalClaims(vertices: contour.VertexCount, offers: checked((6 * contour.QuadCount)), allocator: allocator, observer: workspace);
            foreach (var _ in reserved.Initialize()) { yield return false; }
            for (var start = 0; (start < quads.Length); start += 4) {
                if ((start & 511) == 508) { yield return false; }
                var polygon = quads.Span.Slice(length: 4, start: start);

                for (var corner = 0; (corner < 4); corner++) {
                    _ = reserved.Take(a: polygon[corner], b: polygon[(corner + 1) & 3], owner: 0, entry: out _);
                }
                if (polygon[2] != polygon[3]) { _ = reserved.Take(a: polygon[0], b: polygon[2], owner: 0, entry: out _); }
            }
        }

        if (claimants == 0) { yield break; }
        try {
            taken = new DiagonalClaims(vertices: contour.VertexCount, offers: claimants, allocator: allocator, observer: workspace);
            foreach (var _ in taken.Initialize()) { yield return false; }
            for (var quad = 0; (quad < contour.QuadCount); quad++) {
                if ((quad % ResumeQuads) == (ResumeQuads - 1)) { yield return false; }
                var at = (4 * quad);

                var (a, c, d) = (quads.Span[at], quads.Span[(at + 2)], quads.Span[(at + 3)]);
                if ((c == d) || !(welded || ((a < solved.Length) && solved.Span[a]) || ((c < solved.Length) && solved.Span[c]))) { continue; }
                if (taken.Take(a: a, b: c, owner: quad, entry: out var entry)) { continue; }
                if (welded && (reserved is null)) {
                    foreach (var _ in IndexEdges()) { yield return false; }
                }
                if (!Switch(claims: taken, quad: quad) && welded && Switch(quad: taken.Owner(entry: entry), claims: taken)) { taken.Assign(entry: entry, owner: quad); }
            }
        } finally {
            taken?.Dispose();
            reserved?.Dispose();
        }
    }

    // Whether a quad of four vertex indices splits along its first diagonal, its first corner to its third, rather than
    // its second: the diagonal whose two triangles both face out as the lattice fixed the quad's facing (`axis`, zero
    // for a contour that records none; SdfContourFacing.Splits), where only one's do, since a corner normal is an
    // estimate; else the diagonal whose two triangles both face the
    // way the corner normals point, where only one's do; else
    // the one whose triangles turn least from the normals of their corners that lie on no crease (Turn); else the
    // shorter. A quad around an edge beside a crease that steps across the lattice holds a crease vertex, a vertex of
    // each face and a fourth: split one way, a triangle joins the two faces' vertices across the crease and cuts its
    // corner; split the other, the crease vertex is a corner of both triangles and each lies on one face. Every quad of a
    // contour splits by this one rule.
    private static bool SplitsAlongFirstDiagonal(ReadOnlySpan<float> positions, ReadOnlySpan<float> normals, ReadOnlySpan<float> patches, ReadOnlySpan<bool> features, ReadOnlySpan<int> quad, sbyte axis) {
        var (v0, v1, v2, v3) = (SdfContour.At(values: positions, vertex: quad[0]), SdfContour.At(values: positions, vertex: quad[1]), SdfContour.At(values: positions, vertex: quad[2]), SdfContour.At(values: positions, vertex: quad[3]));

        if (axis != 0) {
            var (first, second) = SdfContourFacing.Splits(axis: axis, normals: normals, patches: patches, positions: positions, quad: quad);

            if (first != second) { return first; }
        }

        var (n0, n1, n2, n3) = (SdfContour.At(values: normals, vertex: quad[0]), SdfContour.At(values: normals, vertex: quad[1]), SdfContour.At(values: normals, vertex: quad[2]), SdfContour.At(values: normals, vertex: quad[3]));
        var outward = (
            X: (((((double)n0.X) + n1.X) + n2.X) + n3.X),
            Y: (((((double)n0.Y) + n1.Y) + n2.Y) + n3.Y),
            Z: (((((double)n0.Z) + n1.Z) + n2.Z) + n3.Z)
        );
        // A split whose triangle is a line (three vertices on one crease, as a diagonal crease through three of the four
        // cells around a lattice edge places them) loses to the other: that triangle's facing is rounding noise, and the
        // other split's two triangles both have area.
        var thinFirst = Math.Min(val1: Thinness(a: v0, b: v1, c: v2), val2: Thinness(a: v0, b: v2, c: v3));
        var thinSecond = Math.Min(val1: Thinness(a: v0, b: v1, c: v3), val2: Thinness(a: v1, b: v2, c: v3));

        if ((thinFirst < SdfContourFacing.SliverRatio) != (thinSecond < SdfContourFacing.SliverRatio)) {
            return (thinFirst >= SdfContourFacing.SliverRatio);
        }

        var alongFirst = (Faces(a: v0, b: v1, c: v2, outward: outward) && Faces(a: v0, b: v2, c: v3, outward: outward));
        var alongSecond = (Faces(a: v0, b: v1, c: v3, outward: outward) && Faces(a: v1, b: v2, c: v3, outward: outward));

        if (alongFirst != alongSecond) {
            return alongFirst;
        }

        var turnFirst = (Turn(a: quad[0], b: quad[1], c: quad[2], features: features, normals: normals, positions: positions) + Turn(a: quad[0], b: quad[2], c: quad[3], features: features, normals: normals, positions: positions));
        var turnSecond = (Turn(a: quad[0], b: quad[1], c: quad[3], features: features, normals: normals, positions: positions) + Turn(a: quad[1], b: quad[2], c: quad[3], features: features, normals: normals, positions: positions));

        return ((Math.Abs(value: (turnFirst - turnSecond)) > TurnTie)
            ? (turnFirst < turnSecond)
            : (DistanceSquared(a: v0, b: v2) <= DistanceSquared(a: v1, b: v3)));
    }
    // How far triangle (a, b, c), wound counter-clockwise, turns from the normals of its corners that lie on no crease:
    // one minus the cosine between its facing and each such corner's normal, summed. A crease vertex's normal blends
    // the faces meeting there and says nothing of which one a triangle lies on.
    private static double Turn(int a, int b, int c, ReadOnlySpan<float> positions, ReadOnlySpan<float> normals, ReadOnlySpan<bool> features) {
        var (ax, ay, az) = (((double)positions[(3 * a)]), ((double)positions[((3 * a) + 1)]), ((double)positions[((3 * a) + 2)]));
        var (ux, uy, uz) = ((positions[(3 * b)] - ax), (positions[((3 * b) + 1)] - ay), (positions[((3 * b) + 2)] - az));
        var (vx, vy, vz) = ((positions[(3 * c)] - ax), (positions[((3 * c) + 1)] - ay), (positions[((3 * c) + 2)] - az));
        var (nx, ny, nz) = (((uy * vz) - (uz * vy)), ((uz * vx) - (ux * vz)), ((ux * vy) - (uy * vx)));
        var length = Math.Sqrt(d: (((nx * nx) + (ny * ny)) + (nz * nz)));

        if (!(length > 0.0)) {
            return 0.0;
        }

        var turn = 0.0;

        foreach (var corner in ((ReadOnlySpan<int>)[a, b, c])) {
            if ((corner < features.Length) && features[corner]) {
                continue;
            }

            turn += (1.0 - ((((nx * normals[(3 * corner)]) + (ny * normals[((3 * corner) + 1)])) + (nz * normals[((3 * corner) + 2)])) / length));
        }

        return turn;
    }
    // Twice triangle (a, b, c)'s area over its longest edge squared: its height as a share of that edge, zero for a line.
    private static double Thinness(Vector3 a, Vector3 b, Vector3 c) {
        var longest = Math.Max(val1: DistanceSquared(a: a, b: b), val2: Math.Max(val1: DistanceSquared(a: b, b: c), val2: DistanceSquared(a: c, b: a)));

        return ((longest > 0.0) ? (((double)Vector3.Cross(vector1: (b - a), vector2: (c - a)).Length()) / longest) : 0.0);
    }
    // Whether triangle (a, b, c), wound counter-clockwise, faces the way `outward` points: (b - a) x (c - a) . outward.
    private static bool Faces(Vector3 a, Vector3 b, Vector3 c, (double X, double Y, double Z) outward) {
        var ux = (((double)b.X) - a.X);
        var uy = (((double)b.Y) - a.Y);
        var uz = (((double)b.Z) - a.Z);
        var vx = (((double)c.X) - a.X);
        var vy = (((double)c.Y) - a.Y);
        var vz = (((double)c.Z) - a.Z);
        var nx = ((uy * vz) - (uz * vy));
        var ny = ((uz * vx) - (ux * vz));
        var nz = ((ux * vy) - (uy * vx));

        return ((((nx * outward.X) + (ny * outward.Y)) + (nz * outward.Z)) >= 0.0);
    }
    private static double DistanceSquared(Vector3 a, Vector3 b) {
        var dx = (((double)b.X) - a.X);
        var dy = (((double)b.Y) - a.Y);
        var dz = (((double)b.Z) - a.Z);

        return (((dx * dx) + (dy * dy)) + (dz * dz));
    }
    // Drops the specks a sheet thinner than the finest cell leaves where it thins to a knife edge (the top of a shell cut
    // where its inside meets its outside): pieces of the surface apart from the rest, each smaller than two lattice cells
    // across and holding under a hundredth of the largest piece's quads. A whole surface that small, a part's own, stays.
    // It runs as steps, a few thousand quads a step, and leaves the kept quads, materials and axes in `kept` once it ends.
    private IEnumerable<bool> WithoutSpecks(Memory<int> quads, Memory<int> materials, Memory<sbyte> axes, Memory<float> positions, SdfRefinementMap? diagnostic, StrongBox<(Memory<int> Quads, Memory<int> Materials, Memory<sbyte> Axes)> kept) {
        var quadCount = materials.Length;

        kept.Value = (quads, materials, axes);
        // Dropping a one-quad piece would require a second piece of at least 101 quads.
        if (quadCount < 102) { yield break; }
        var vertexCount = (positions.Length / 3);
        using var pieceSets = new DisjointSet(count: vertexCount, owner: m_observer);

        int Root(int vertex) => pieceSets.Find(element: vertex);

        for (var start = 0; (start < quadCount); start += ResumeQuads) {
            var end = Math.Min(val1: quadCount, val2: (start + ResumeQuads));
            var indices = quads.Span;

            for (var at = (4 * start); (at < (4 * end)); at += 4) {
                var first = indices[at];

                pieceSets.Union(first: first, second: indices[(at + 1)]);
                pieceSets.Union(first: first, second: indices[(at + 2)]);
                pieceSets.Union(first: first, second: indices[(at + 3)]);
            }
            yield return false;
        }

        // A root is a vertex index. Its one-based piece number becomes negative
        // if that piece is to be discarded. No second lookup table is needed.
        using var pieceOf = OwnedBuffer<int>.OfLength(allocator: m_allocator, clear: true, length: vertexCount, observer: m_observer);
        using var pieces = new OwnedBuffer<(int Root, int Quads, Vector3 Low, Vector3 High)>(m_allocator, m_observer);
        var largest = 0;

        void Bound(int start, int end) {
            var indices = quads.Span;
            var points = MemoryMarshal.Cast<float, Vector3>(span: positions.Span);

            for (var at = (4 * start); (at < (4 * end)); at += 4) {
                var root = Root(vertex: indices[at]);
                ref var number = ref pieceOf[root];

                if (number == 0) {
                    pieces.Add(item: (root, 0, new Vector3(value: float.PositiveInfinity), new Vector3(value: float.NegativeInfinity)));
                    number = pieces.Length;
                }
                ref var piece = ref pieces[(number - 1)];

                piece.Quads++;
                largest = Math.Max(val1: largest, val2: piece.Quads);
                // From one percent of the entire mesh on, no possible largest
                // component can make this piece small enough to discard.
                if ((100L * piece.Quads) >= quadCount) { continue; }
                for (var corner = 0; (corner < 4); corner++) {
                    var point = points[indices[(at + corner)]];

                    piece.Low = Vector3.Min(value1: piece.Low, value2: point);
                    piece.High = Vector3.Max(value1: piece.High, value2: point);
                }
            }
        }

        for (var start = 0; (start < quadCount); start += ResumeQuads) {
            Bound(end: Math.Min(val1: quadCount, val2: (start + ResumeQuads)), start: start);
            yield return false;
        }
        if (pieces.Length < 2) {
            yield break;
        }

        var reach = (2f * ContourCell.Length());
        var specks = 0;

        for (var at = 0; (at < pieces.Length); at++) {
            var piece = pieces[at];

            if (((100L * piece.Quads) < largest) && ((piece.High - piece.Low).Length() < reach)) {
                pieceOf[piece.Root] = -(at + 1);
                specks++;
            }
        }
        if (specks == 0) {
            yield break;
        }

        // A hole's faces point into enclosed air, so its signed volume is negative. Keep diagnostic evidence only for
        // those discarded pieces. A dropped island of solid must still count as missing in the audit.
        var volumes = ((diagnostic is null) ? null : new Dictionary<int, double>(capacity: specks));
        var removed = ((diagnostic is null) ? null : new List<(int Root, Vector3 A, Vector3 B, Vector3 C, Vector3 D)>());

        // Extraction owns all three output planes. Compact in source order so
        // the write cursor never overtakes the next unread quad.
        var written = 0;

        void Drop(int start, int end) {
            var indices = quads.Span;
            var colors = materials.Span;
            var directions = axes.Span;

            for (var quad = start; (quad < end); quad++) {
                var at = (4 * quad);
                var root = Root(vertex: indices[at]);
                var number = pieceOf[root];

                if (number < 0) {
                    if ((removed is not null) && (volumes is not null)) {
                        var a = SdfContour.At(values: positions.Span, vertex: quads.Span[at]);
                        var b = SdfContour.At(values: positions.Span, vertex: quads.Span[(at + 1)]);
                        var c = SdfContour.At(values: positions.Span, vertex: quads.Span[(at + 2)]);
                        var d = SdfContour.At(values: positions.Span, vertex: quads.Span[(at + 3)]);
                        var origin = pieces[(-number - 1)].Low;
                        var volume = Vector3.Dot(vector1: (a - origin), vector2: (Vector3.Cross(vector1: (b - origin), vector2: (c - origin)) + Vector3.Cross(vector1: (c - origin), vector2: (d - origin))));

                        volumes[root] = (volumes.GetValueOrDefault(key: root) + volume);
                        removed.Add(item: (root, a, b, c, d));
                    }
                    continue;
                }
                if (written != quad) {
                    indices.Slice(length: 4, start: at).CopyTo(destination: indices[(written * 4)..]);
                    colors[written] = colors[quad];
                    directions[written] = directions[quad];
                }
                written++;
            }
        }

        for (var start = 0; (start < quadCount); start += ResumeQuads) {
            Drop(end: Math.Min(val1: quadCount, val2: (start + ResumeQuads)), start: start);
            yield return false;
        }

        if ((diagnostic is not null) && (removed is not null) && (volumes is not null)) {
            var air = new List<Vector3>();

            foreach (var (root, a, b, c, d) in removed) {
                if (volumes[root] >= 0.0) { continue; }
                air.Add(item: a);
                air.Add(item: b);
                air.Add(item: c);
                if (c != d) {
                    air.Add(item: a);
                    air.Add(item: c);
                    air.Add(item: d);
                }
            }
            diagnostic.ClosedAir = air.ToArray();
        }
        kept.Value = (quads[..(written * 4)], materials[..written], axes[..written]);
    }
    // A cell's index in every per-cell table, as the band numbers the cells it keeps, or -1 for a cell it keeps no state
    // for, which no walk marks and a read through -1 refuses (SdfLatticeBand's invariant).
    private int CellIndex(int x, int y, int z) => m_band.CellIndex(x: x, y: y, z: z);
    // A coarse sample's value and material, through the band: a block that stores none reads its fill and material zero.
    private float ValueAt(int x, int y, int z) => m_reads.Value(x: x, y: y, z: z);
    private int MaterialOf(int x, int y, int z) => m_reads.Material(x: x, y: y, z: z);
    // A coarse sample's gradient: zero where none was asked.
    private Vector3 GradientAt(int x, int y, int z) {
        var block = m_band.BlockOf(x: x, y: y, z: z);
        var slot = m_gradientSlots[block];

        return ((slot < 0) ? Vector3.Zero : m_gradientBlocks[((slot * SdfLatticeBand.BlockSamples) + SdfLatticeBand.Local(x: x, y: y, z: z))]);
    }
    // The gradient a coarse sample's answer writes, in a block HoldGradients gave a slot.
    private ref Vector3 GradientSlot(int x, int y, int z) {
        var slot = m_gradientSlots[m_band.BlockOf(x: x, y: y, z: z)];

        return ref m_gradientBlocks[((slot * SdfLatticeBand.BlockSamples) + SdfLatticeBand.Local(x: x, y: y, z: z))];
    }

    // Marks a block whose gradients a row asks for (WantedGradients), on the thread that lists the gradient rows; and once
    // they are listed, gives each marked block a slot. SurfaceRows allocates the blocks after admission.
    private const int WantedGradients = -2;

    private void WantGradients(int block) {
        if (m_gradientSlots[block] == -1) { m_gradientSlots[block] = WantedGradients; }
    }
    private IEnumerable<bool> NumberGradientBlocks() {
        var slots = 0;

        for (var block = 0; (block < m_gradientSlots.Length); block++) {
            if ((block & 2047) == 2047) { yield return false; }
            if (m_gradientSlots[block] == WantedGradients) { m_gradientSlots[block] = slots++; }
        }
        m_gradientBlockCount = slots;
    }
    // Whether a fine place lies at a coarse sample, every coordinate a multiple of the factor, and which: FineCell's cell
    // (its division by the reciprocal) and the place's near or far face along each axis.
    private bool TryCoarse((int X, int Y, int Z, int LX, int LY, int LZ) cell, out int x, out int y, out int z) {
        var factor = m_factors;

        var (cx, cy, cz, lx, ly, lz) = cell;

        x = (cx + ((lx == 0) ? 0 : 1));
        y = (cy + ((ly == 0) ? 0 : 1));
        z = (cz + ((lz == 0) ? 0 : 1));
        return (((lx == 0) || (lx == factor.X)) && ((ly == 0) || (ly == factor.Y)) && ((lz == 0) || (lz == factor.Z)));
    }
    private long FineKey(int x, int y, int z) => (x + (((long)m_fineRowLength) * (y + (((long)m_fineColumnLength) * z))));
    private (int X, int Y, int Z) FineCoordinates(long key) {
        if (key <= uint.MaxValue) {
            var row = m_byFineRow.Divide(value: ((uint)key));
            var z = m_byFineColumn.Divide(value: row);

            return (((int)(((uint)key) - (row * ((uint)m_fineRowLength)))), ((int)(row - (z * ((uint)m_fineColumnLength)))), ((int)z));
        }
        var (wideRow, x) = Math.DivRem(left: key, right: m_fineRowLength);
        var (wideZ, y) = Math.DivRem(left: wideRow, right: m_fineColumnLength);
        return (((int)x), ((int)y), ((int)wideZ));
    }
    private void Divide(SdfLatticeAxes factor) {
        m_fineRowLength = (((m_samplesX - 1) * factor.X) + 1);
        m_fineColumnLength = (((m_samplesY - 1) * factor.Y) + 1);
        m_byFineRow = new ReciprocalDivisor32(divisor: checked((uint)m_fineRowLength));
        m_byFineColumn = new ReciprocalDivisor32(divisor: checked((uint)m_fineColumnLength));
        m_byFactor = (new(divisor: ((uint)factor.X)), new(divisor: ((uint)factor.Y)), new(divisor: ((uint)factor.Z)));
    }
    // The coarse cell a fine sample interpolates in and its position there, each in [0, 1].
    private (int X, int Y, int Z, float U, float V, float W) Interpolant(int x, int y, int z) {
        var (cx, cy, cz, lx, ly, lz) = FineCell(x: x, y: y, z: z);

        return (cx, cy, cz, (((float)lx) / m_factors.X), (((float)ly) / m_factors.Y), (((float)lz) / m_factors.Z));
    }
    // The slot in m_fineValues of a measured fine sample, or -1 for a coarse sample or one no measured cell holds. A
    // sample on a cell's face, edge or corner is held by every cell about it; any measured one answers it.
    private int FineSlot(int x, int y, int z) {
        var (cx, cy, cz, lx, ly, lz) = FineCell(x: x, y: y, z: z);

        return FineSlot(cx: cx, cy: cy, cz: cz, lx: lx, ly: ly, lz: lz);
    }
    // The coarse cell a fine sample interpolates in (the last cell along an axis for a sample on the lattice's far face)
    // and the sample's place in it, 0 through m_factor along each axis.
    private (int X, int Y, int Z, int LX, int LY, int LZ) FineCell(int x, int y, int z) {
        var factor = m_factors;
        var cx = Math.Min(val1: ((int)m_byFactor.X.Divide(value: ((uint)x))), val2: (m_samplesX - 2));
        var cy = Math.Min(val1: ((int)m_byFactor.Y.Divide(value: ((uint)y))), val2: (m_samplesY - 2));
        var cz = Math.Min(val1: ((int)m_byFactor.Z.Divide(value: ((uint)z))), val2: (m_samplesZ - 2));

        return (cx, cy, cz, (x - (cx * factor.X)), (y - (cy * factor.Y)), (z - (cz * factor.Z)));
    }
    // The primary cell answers interior samples directly. A face can have a sample only another holder measured.
    private int FineSlot(int cx, int cy, int cz, int lx, int ly, int lz) {
        if (m_cellBlocks.Length == 0) { return -1; }

        var primary = BlockOfCell(x: cx, y: cy, z: cz);

        if ((primary >= 0) && (ReadSlot(block: primary, lx: lx, ly: ly, lz: lz) is var slot and >= 0)) { return slot; }
        if (!OnCellFace(at: lx, factor: m_factors.X) && !OnCellFace(at: ly, factor: m_factors.Y) && !OnCellFace(at: lz, factor: m_factors.Z)) { return -1; }

        foreach (var (hx, hy, hz) in HoldersOf(cx: cx, cy: cy, cz: cz, lx: lx, ly: ly, lz: lz)) {
            var block = BlockOfCell(x: hx, y: hy, z: hz);

            if ((block < 0) || (block == primary)) { continue; }
            var (bx, by, bz) = PlaceIn(cx: cx, cy: cy, cz: cz, hx: hx, hy: hy, hz: hz, lx: lx, ly: ly, lz: lz);
            if (ReadSlot(block: block, lx: bx, ly: by, lz: bz) is var other and >= 0) { return other; }
        }
        return -1;
    }
    // A cell's measured block (m_blocks), or -1 for an unmeasured cell, a cell the band keeps no state for among them.
    private int BlockOfCell(int x, int y, int z) => ((CellIndex(x: x, y: y, z: z) is var cell and >= 0) ? m_cellBlocks[cell] : -1);
    private int ReadSlot(int block, int lx, int ly, int lz) {
        ref var slot = ref SlotIn(block: block, lx: lx, ly: ly, lz: lz);

        return (System.Runtime.CompilerServices.Unsafe.IsNullRef(source: ref slot) ? -1 : slot);
    }
    private ref int SlotIn(int block, int lx, int ly, int lz) {
        ref readonly var header = ref m_blocks[block];
        var sx = header.GridShifts & 31;
        var sy = (header.GridShifts >> 5) & 31;
        var sz = (header.GridShifts >> 10);

        var (x, y, z) = ((lx >> sx), (ly >> sy), (lz >> sz));
        if (((lx ^ (x << sx)) | (ly ^ (y << sy)) | (lz ^ (z << sz))) == 0) {
            return ref m_blockSlots[(header.First + BoxCells3.Flatten(x: x, y: y, z: z, width: header.Width, height: header.Height))];
        }

        return ref NearSlot(block: header, lx: lx, ly: ly, lz: lz);
    }
    // The stored grid already gives the first-round step and extents of a two-round block.
    private NearShape NearGrid(in SlotBlock block) => new(Step: UnpackStride(packed: block.GridShifts),
        Count: new(X: (block.Width - 1), Y: (block.Height - 1), Z: (m_factors.Z >> (block.GridShifts >> 10))), Stride: block.Stride);
    private ref int NearSlot(in SlotBlock block, int lx, int ly, int lz) {
        if ((block.NearWord < 0) || (m_nearTables.Length == 0)) { return ref System.Runtime.CompilerServices.Unsafe.NullRef<int>(); }

        // Every sub-cell starts on the block's stride, including the off-grid
        // second round. Reject nonmembers before walking the near mask.
        var stride = block.Stride;

        if (((lx & (stride.X - 1)) | (ly & (stride.Y - 1)) | (lz & (stride.Z - 1))) != 0) {
            return ref System.Runtime.CompilerServices.Unsafe.NullRef<int>();
        }
        var shape = NearGrid(block: block);
        var mask = m_nearWords.AsSpan(start: block.NearWord, length: shape.Words);
        var bit = shape.FirstMeasured(lx: lx, ly: ly, lz: lz, mask: mask);

        if (bit < 0) { return ref System.Runtime.CompilerServices.Unsafe.NullRef<int>(); }

        var word = (bit >> 6);
        var rank = (m_nearPrefix[(block.NearWord + word)] + BitOperations.PopCount(value: mask[word] & (bit & 63).LowMask<ulong>()));
        ref readonly var table = ref m_nearTables[rank];

        var (bx, by, bz) = shape.StartOf(bit: bit);
        var (x, y, z) = ((lx - bx), (ly - by), (lz - bz));
        var place = NearShape.LocalBit(x: (x >> (block.StrideShifts & 31)), y: (y >> ((block.StrideShifts >> 5) & 31)), z: (z >> (block.StrideShifts >> 10)));

        if ((table.Places & (1u << place)) == 0) { return ref System.Runtime.CompilerServices.Unsafe.NullRef<int>(); }
        return ref m_nearSlots[(table.First + BitOperations.PopCount(value: table.Places & place.LowMask<uint>()))];
    }
    // The place, 0 through m_factor along each axis, at which holder (hx, hy, hz) holds place (lx, ly, lz) of cell
    // (cx, cy, cz) (HoldersOf).
    private (int X, int Y, int Z) PlaceIn(int cx, int cy, int cz, int hx, int hy, int hz, int lx, int ly, int lz) {
        var factor = m_factors;

        return ((lx - ((hx - cx) * factor.X)), (ly - ((hy - cy) * factor.Y)), (lz - ((hz - cz) * factor.Z)));
    }
    private static int GridPlaces(SdfLatticeAxes factor) => (((factor.X + 1) * (factor.Y + 1)) * (factor.Z + 1));
    // A measured fine sample's value by its slot: the value CloseSheets closed it at, or the one measured.
    private float MeasuredValue(int slot) {
        if (m_closedCount == 0) { return m_fineValues[slot]; }

        var closed = m_closedValues[slot];

        return (float.IsNaN(f: closed) ? m_fineValues[slot] : closed);
    }
    // A fine sample's value: the coarse sample's at a coarse position, the measured one in a measured cell, and otherwise
    // the trilinear interpolation of its coarse cell's corners. Sample also says whether it was measured (a coarse
    // sample's, or one a measured cell holds) rather than interpolated.
    private float FineValue(int x, int y, int z) => Sample(x: x, y: y, z: z).Value;
    // A fine sample's value (FineValue) and whether it was measured, from one lookup of its cell.
    private (bool Measured, float Value) Sample(int x, int y, int z) {
        if (TrySampleValue(x: x, y: y, z: z, value: out var measured)) { return (true, measured); }

        return (false, Interpolated(x: x, y: y, z: z));
    }
    // An unmeasured fine sample's value: the trilinear interpolation of its coarse cell's corners.
    private float Interpolated(int x, int y, int z) {
        Span<StrideCorner> corners = stackalloc StrideCorner[8];
        var count = StrideCorners(corners: corners, x: x, y: y, z: z);

        if (count == 0) { return CoarseValue(x: x, y: y, z: z); }

        var sum = 0f;

        foreach (var corner in corners[..count]) {
            var (gx, gy, gz) = (corner.X, corner.Y, corner.Z);

            sum += (corner.Weight * (TrySampleValue(x: gx, y: gy, z: gz, value: out var value) ? value : CoarseValue(x: gx, y: gy, z: gz)));
        }

        return sum;
    }
    private bool TrySampleValue(int x, int y, int z, out float value) {
        var cell = FineCell(x: x, y: y, z: z);

        if (TryCoarse(cell: cell, x: out var sx, y: out var sy, z: out var sz)) {
            value = ValueAt(x: sx, y: sy, z: sz);
            return true;
        }
        var (cx, cy, cz, lx, ly, lz) = cell;
        var slot = FineSlot(cx: cx, cy: cy, cz: cz, lx: lx, ly: ly, lz: lz);

        value = ((slot >= 0) ? MeasuredValue(slot: slot) : default);
        return (slot >= 0);
    }
    // The trilinear weight of a cell's corner (x | y << 1 | z << 2) at position (u, v, w) in the cell, each in [0, 1].
    private static float CornerWeight(int corner, float u, float v, float w) =>
        (((((corner & 1) == 1) ? u : (1f - u)) * ((((corner >> 1) & 1) == 1) ? v : (1f - v))) * ((((corner >> 2) & 1) == 1) ? w : (1f - w)));
    // A fine sample's value as its coarse cell's corners interpolate it.
    private float CoarseValue(int x, int y, int z) {
        var (cx, cy, cz, u, v, w) = Interpolant(x: x, y: y, z: z);
        var sum = 0f;

        for (var corner = 0; (corner < 8); corner++) {
            var (dx, dy, dz) = (corner & 1, (corner >> 1) & 1, (corner >> 2) & 1);
            var weight = CornerWeight(corner: corner, u: u, v: v, w: w);

            sum += (weight * ValueAt(x: (cx + dx), y: (cy + dy), z: (cz + dz)));
        }

        return sum;
    }
    // The measured cell whose stride grid is finest among those holding a fine sample (a sample on a cell's face, edge or
    // corner is held by every cell about it), that stride, and the sample's place in that cell, 0 through m_factor along
    // each axis; a zero stride where no measured cell holds it. A holder's stride there is its own, or twice it in a
    // sub-cell its second round left to interpolate (StrideAt). Every such stride is a power of two dividing m_factor, so
    // the finest holder's stride cell about the sample is one every holder agrees on.
    private (SdfLatticeAxes Stride, int X, int Y, int Z, int LX, int LY, int LZ) StrideHolder(int x, int y, int z) {
        (SdfLatticeAxes Stride, int X, int Y, int Z, int LX, int LY, int LZ) best = default;

        if (m_cellBlocks.Length == 0) { return best; }

        var (cx, cy, cz, lx, ly, lz) = FineCell(x: x, y: y, z: z);

        // A shared face or edge constrains interpolation only along the axes that run through it.
        var alongX = !OnCellFace(at: lx, factor: m_factors.X);
        var alongY = !OnCellFace(at: ly, factor: m_factors.Y);
        var alongZ = !OnCellFace(at: lz, factor: m_factors.Z);

        foreach (var (hx, hy, hz) in HoldersOf(cx: cx, cy: cy, cz: cz, lx: lx, ly: ly, lz: lz)) {
            if (BlockOfCell(x: hx, y: hy, z: hz) is not (var block and >= 0)) { continue; }

            var (bx, by, bz) = PlaceIn(cx: cx, cy: cy, cz: cz, hx: hx, hy: hy, hz: hz, lx: lx, ly: ly, lz: lz);
            var stride = StrideAt(block: block, lx: bx, ly: by, lz: bz);

            if ((best.Stride == default) || (alongX && (stride.X < best.Stride.X)) ||
                (alongY && (stride.Y < best.Stride.Y)) || (alongZ && (stride.Z < best.Stride.Z))) { best = (stride, hx, hy, hz, bx, by, bz); }
        }

        return best;
    }

    // One corner of the stride cell an unmeasured fine sample interpolates in, in fine coordinates, and its trilinear
    // weight there.
    private readonly record struct StrideCorner(int X, int Y, int Z, float Weight);

    // Writes the corners, of positive weight, of the stride cell a fine sample off its measured holder's stride grid
    // interpolates in (StrideHolder's finest holder, so every holder of a shared face reads the same cell) and returns
    // how many; zero where no measured holder of a stride past one holds the sample, which then interpolates its coarse
    // cell. The corners lie on the holder's stride grid, so each is a coarse sample or a measured one.
    private int StrideCorners(int x, int y, int z, Span<StrideCorner> corners) {
        var holder = StrideHolder(x: x, y: y, z: z);

        if ((holder.Stride == default) || (holder.Stride == SdfLatticeAxes.One)) { return 0; }

        var (factor, stride) = (m_factors, holder.Stride);
        var (lastX, lastY, lastZ) = ((factor.X - stride.X), (factor.Y - stride.Y), (factor.Z - stride.Z));
        var (bx, by, bz) = (Math.Min(val1: ((holder.LX / stride.X) * stride.X), val2: lastX), Math.Min(val1: ((holder.LY / stride.Y) * stride.Y), val2: lastY), Math.Min(val1: ((holder.LZ / stride.Z) * stride.Z), val2: lastZ));
        var (u, v, w) = ((((float)(holder.LX - bx)) / stride.X), (((float)(holder.LY - by)) / stride.Y), (((float)(holder.LZ - bz)) / stride.Z));
        var count = 0;

        for (var corner = 0; (corner < 8); corner++) {
            var (dx, dy, dz) = (corner & 1, (corner >> 1) & 1, (corner >> 2) & 1);
            var weight = CornerWeight(corner: corner, u: u, v: v, w: w);

            if (weight == 0f) { continue; }
            corners[count++] = new StrideCorner(
                Weight: weight,
                X: (((holder.X * factor.X) + bx) + (dx * stride.X)),
                Y: (((holder.Y * factor.Y) + by) + (dy * stride.Y)),
                Z: (((holder.Z * factor.Z) + bz) + (dz * stride.Z))
            );
        }

        return count;
    }
    // Whether a fine sample lies inside: FineValue's sign, kept per fine key once read, since the contour's corner masks
    // and CloseSheets' line scans read each sample's sign many times. AnswerRefinement clears the signs, and CloseSample
    // forgets those its closing changes (ForgetSigns). Parallel contour readers can fill different bits of one word, which
    // holds 64 samples' bits, so a bit is published by Interlocked.Or, the sign before the known bit, and a reader that
    // sees the known bit (Volatile.Read) sees the sign. Every writer of one bit writes the same sign, since FineValue
    // reads only values CloseSheets has fixed. The words are sized before any parallel reader (SizeSigns, from
    // PrepareCrossings).
    private bool FineInside(int x, int y, int z) => FineInside(key: FineKey(x: x, y: y, z: z));
    private bool FineInside(long key) {
        if (m_factors == SdfLatticeAxes.One) {
            var (sx, sy, sz) = FineCoordinates(key: key);

            return (ValueAt(x: sx, y: sy, z: sz) < 0f);
        }
        if (!m_cacheFineSigns) {
            var (fx, fy, fz) = FineCoordinates(key: key);
            return (FineValue(x: fx, y: fy, z: fz) < 0f);
        }
        if (m_signKnown.Length == 0) { SizeSigns(); }

        var word = (((int)key) >> 6);
        var bit = (1UL << (((int)key) & 63));

        if ((Volatile.Read(location: ref m_signKnown[word]) & bit) != 0UL) { return ((Volatile.Read(location: ref m_signInside[word]) & bit) != 0UL); }

        var (x, y, z) = FineCoordinates(key: key);
        var inside = (FineValue(x: x, y: y, z: z) < 0f);

        if (inside) { _ = Interlocked.Or(location1: ref m_signInside[word], value: bit); }
        _ = Interlocked.Or(location1: ref m_signKnown[word], value: bit);
        return inside;
    }
    // Sizes FineInside's sign words to the fine lattice, cleared, where they are not sized yet: on one thread, before any
    // reader that runs beside others.
    private void SizeSigns() {
        if (!m_cacheFineSigns || (m_factors == SdfLatticeAxes.One) || (m_signKnown.Length != 0)) { return; }

        var count = ((((long)m_fineRowLength) * m_fineColumnLength) * (((m_samplesZ - 1) * m_factors.Z) + 1));
        var words = ((int)count.CeilingDivide(divisor: 64L));

        m_signKnown.Resize(words);
        m_signInside.Resize(words);
    }
    // Forgets the cached sign of every fine sample whose value reads the measured sample at (x, y, z), so FineInside reads
    // each again from the values: the sample itself, and every sample a stride cell with it as a corner interpolates. Such
    // a sample's finest measured holder (StrideHolder) holds (x, y, z) in its closed box and lies within its stride of it,
    // so the box of the widest stride among the measured cells holding (x, y, z) (CoarsestStride) covers them all.
    // CloseSample calls it on one thread, before the contour can read in parallel.
    private void ForgetSigns(int x, int y, int z) {
        if (m_signKnown.Length == 0) { return; }

        var (cellsX, cellsY) = ((m_samplesX - 1), (m_samplesY - 1));
        var reach = default(SdfLatticeAxes);

        foreach (var (cx, cy, cz) in HoldersOf(x: x, y: y, z: z)) {
            if (CellIndex(x: cx, y: cy, z: cz) is var holder and >= 0) { reach = SdfLatticeAxes.MaxOf(left: reach, right: CoarsestStride(cell: holder)); }
        }

        var (lastX, lastY, lastZ) = ((cellsX * m_factors.X), (cellsY * m_factors.Y), ((m_samplesZ - 1) * m_factors.Z));
        var known = m_signKnown.GetSpan();
        var inside = m_signInside.GetSpan();

        for (var fz = Math.Max(val1: 0, val2: (z - reach.Z)); (fz <= Math.Min(val1: lastZ, val2: (z + reach.Z))); fz++) {
            for (var fy = Math.Max(val1: 0, val2: (y - reach.Y)); (fy <= Math.Min(val1: lastY, val2: (y + reach.Y))); fy++) {
                for (var fx = Math.Max(val1: 0, val2: (x - reach.X)); (fx <= Math.Min(val1: lastX, val2: (x + reach.X))); fx++) {
                    var key = ((int)FineKey(x: fx, y: fy, z: fz));

                    BitWords.Remove(index: key, words: known);
                    BitWords.Remove(index: key, words: inside);
                }
            }
        }
    }
    // A fine sample's gradient: the one measured there, or else the trilinear interpolation of its coarse cell's corners'.
    private bool TryFineGradient(int x, int y, int z, out Vector3 gradient) {
        var slot = FineSlot(x: x, y: y, z: z);

        if (BitWords.Contains(index: slot, words: m_gradientAnswered.GetSpan())) {
            gradient = m_fineGradients[slot];
            return true;
        }
        gradient = default;
        return false;
    }
    private Vector3 FineGradient(int x, int y, int z) {
        if (TryCoarse(cell: FineCell(x: x, y: y, z: z), x: out var sx, y: out var sy, z: out var sz)) { return GradientAt(x: sx, y: sy, z: sz); }

        if (TryFineGradient(x: x, y: y, z: z, gradient: out var measured)) {
            return measured;
        }

        Span<StrideCorner> corners = stackalloc StrideCorner[8];
        var count = StrideCorners(corners: corners, x: x, y: y, z: z);

        if (count == 0) { return CoarseGradient(x: x, y: y, z: z); }

        var sum = Vector3.Zero;

        foreach (var corner in corners[..count]) {
            var (gx, gy, gz) = (corner.X, corner.Y, corner.Z);

            sum += (corner.Weight * (TryCoarse(cell: FineCell(x: gx, y: gy, z: gz), x: out var cornerX, y: out var cornerY, z: out var cornerZ)
                ? GradientAt(x: cornerX, y: cornerY, z: cornerZ)
                : (TryFineGradient(x: gx, y: gy, z: gz, gradient: out var cornerGradient) ? cornerGradient : CoarseGradient(x: gx, y: gy, z: gz))));
        }

        return sum;
    }
    // A fine sample's gradient as its coarse cell's corners' gradients interpolate it.
    private Vector3 CoarseGradient(int x, int y, int z) {
        var (cx, cy, cz, u, v, w) = Interpolant(x: x, y: y, z: z);
        var sum = Vector3.Zero;

        for (var corner = 0; (corner < 8); corner++) {
            var (dx, dy, dz) = (corner & 1, (corner >> 1) & 1, (corner >> 2) & 1);
            var weight = CornerWeight(corner: corner, u: u, v: v, w: w);

            sum += (GradientAt(x: (cx + dx), y: (cy + dy), z: (cz + dz)) * weight);
        }

        return sum;
    }
    // A fine sample's material: the sample's own where it was measured, else its nearest coarse sample's.
    private int MaterialAt(long key) {
        var factor = m_factors;

        var (fx, fy, fz) = FineCoordinates(key: key);

        if (factor == SdfLatticeAxes.One) {
            return MaterialOf(x: fx, y: fy, z: fz);
        }

        if (FineSlot(x: fx, y: fy, z: fz) is var slot and >= 0) {
            return m_fineMaterials[slot];
        }

        // A sample off its measured cell's stride grid takes the nearest place on it.
        var holder = StrideHolder(x: fx, y: fy, z: fz);

        if ((holder.Stride != default) && (holder.Stride != SdfLatticeAxes.One)) {
            static int Nearest(int place, int stride, int factor) => Math.Min(val1: ((((2 * place) + stride) / (2 * stride)) * stride), val2: factor);

            var (gx, gy, gz) = (((holder.X * factor.X) + Nearest(place: holder.LX, stride: holder.Stride.X, factor: factor.X)), ((holder.Y * factor.Y) + Nearest(place: holder.LY, stride: holder.Stride.Y, factor: factor.Y)), ((holder.Z * factor.Z) + Nearest(place: holder.LZ, stride: holder.Stride.Z, factor: factor.Z)));

            if (FineSlot(x: gx, y: gy, z: gz) is var nearest and >= 0) { return m_fineMaterials[nearest]; }
            (fx, fy, fz) = (gx, gy, gz);
        }

        return MaterialOf(
            x: (((fx * 2) + factor.X) / (2 * factor.X)),
            y: (((fy * 2) + factor.Y) / (2 * factor.Y)),
            z: (((fz * 2) + factor.Z) / (2 * factor.Z))
        );
    }

    // The lattice as the contouring reads it, at the fine spacing once refined: corner values in world units of field,
    // cell coordinates scaled per axis, and a normal trilinearly interpolated from the gradients of the eight samples
    // around a point.
    // The coarse samples' signs as a cell's patches read them (SdfDualContouring.PatchesAt): a corner's key packs its
    // coordinates, 21 bits each, so its sign is read straight from the band, as the unrefined lattice's FineInside reads it.
    private readonly struct CoarseSigns(SdfLatticeSamples.Reader reads, int cellsX, int cellsY, int cellsZ) : ISdfCornerSigns {
        private const int Bits = 21;
        private const long Field = ((1L << Bits) - 1L);

        public int CellsX => cellsX;
        public int CellsY => cellsY;
        public int CellsZ => cellsZ;

        public long Corner(int x, int y, int z) => ((uint)x) | (((long)y) << Bits) | (((long)z) << (2 * Bits));
        public bool Inside(long corner) => (reads.Value(x: ((int)(corner & Field)), y: ((int)((corner >> Bits) & Field)), z: ((int)(corner >> (2 * Bits)))) < 0f);
    }
    private readonly struct Lattice(SdfSampledLattice owner, OwnedBuffer<int>? crossingIndex) : ISdfRefinedContourLattice {
        // A run uses one refinement. Every crossing and patch reads this same world spacing.
        private readonly Vector3 m_cell = owner.ContourCell;

        public SdfGeometryPackets? Geometry => owner.Geometry;

        public void Phase(string phase) => owner.m_contourPhase = phase;
        public double Crossing(int x, int y, int z, int axis, int length, out int index) {
            index = owner.CrossingIndex(key: CrossingKey(start: owner.FineKey(x: x, y: y, z: z), axis: axis, length: length), index: crossingIndex);
            return (((index >= 0) && owner.m_crossingAnswersReady && owner.m_crossingData[index].Searched)
                ? owner.m_crossingData[index].Position : owner.LinearCrossing(axis: axis, length: length, x: x, y: y, z: z));
        }

        public IAllocationObserver? Workspace => owner.m_observer;
        public IAllocator? Allocator => owner.m_allocator;
        public int CellsX => ((owner.m_samplesX - 1) * owner.m_factors.X);
        public int CellsY => ((owner.m_samplesY - 1) * owner.m_factors.Y);
        public int CellsZ => ((owner.m_samplesZ - 1) * owner.m_factors.Z);
        public (double X, double Y, double Z)? CellExtent => (m_cell.X, m_cell.Y, m_cell.Z);
        public SdfLatticeAxes Refinement => owner.m_factors;
        public ReadOnlySpan<long> CrossingKeys => owner.m_crossingKeys.GetSpan();
        public ReadOnlySpan<SdfCrossedCell> CrossedFineCells => owner.m_crossedFineCells.GetSpan();
        public ReadOnlySpan<(int Index, byte Mask)> CrossedCoarseCells => owner.m_crossedCoarseCells.GetSpan();

        public (int X, int Y, int Z) Coordinates(long corner) => owner.FineCoordinates(key: corner);
        // A cell the band keeps no state for is neither refined nor measured, and has stride one.
        public bool Refined(int x, int y, int z) => ((owner.m_refined.Length > 0) && (owner.CellIndex(x: x, y: y, z: z) is var cell and >= 0) && owner.m_refined[cell]);

        public bool HasClosingBlocks => (owner.m_closingBlocks is not null);

        public bool TryClosingBlock(int x, int y, int z, out (int X, int Y, int Z, SdfLatticeAxes Size) block) =>
            owner.m_closingBlocks!.TryGetValue(key: owner.CellIndex(x: x, y: y, z: z), value: out block);
        public bool Measured(int x, int y, int z) => ((owner.CellIndex(x: x, y: y, z: z) is var cell and >= 0) && owner.m_measured[cell]);
        public SdfLatticeAxes Stride(int x, int y, int z) => ((owner.CellIndex(x: x, y: y, z: z) is var cell and >= 0) ? owner.StrideOf(cell: cell) : SdfLatticeAxes.One);
        public long Corner(int x, int y, int z) => owner.FineKey(x: x, y: y, z: z);
        public bool Inside(long corner) => owner.FineInside(key: corner);
        public double Value(int x, int y, int z) => owner.FineValue(x: x, y: y, z: z);
        public (double X, double Y, double Z) World(double x, double y, double z) =>
            ((owner.m_origin.X + (x * m_cell.X)), (owner.m_origin.Y + (y * m_cell.Y)), (owner.m_origin.Z + (z * m_cell.Z)));

        public double FeatureReach => 0.5;
        public bool CrossingNormals => true;

        // A closed sheet retains its displaced crossing and a searched root stays on its edge.
        public bool? TryCrossingNormal(int index, out double nx, out double ny, out double nz) {
            if ((index >= 0) && owner.m_crossingAnswersReady) {
                ref readonly var crossing = ref owner.m_crossingData[index];

                if (crossing.RejectNormal) {
                    nx = ny = nz = 0.0;
                    return false;
                }
                if (crossing.HasNormal) {
                    (nx, ny, nz) = (crossing.Normal.X, crossing.Normal.Y, crossing.Normal.Z);
                    return true;
                }
            }
            nx = ny = nz = 0.0;
            return null;
        }
        public bool TryNormal(double x, double y, double z, out double nx, out double ny, out double nz) {
            var cell = m_cell;
            var cellsX = CellsX;
            var cellsY = CellsY;
            var cellsZ = CellsZ;
            var lx = Math.Clamp(max: cellsX, min: 0.0, value: ((x - owner.m_origin.X) / cell.X));
            var ly = Math.Clamp(max: cellsY, min: 0.0, value: ((y - owner.m_origin.Y) / cell.Y));
            var lz = Math.Clamp(max: cellsZ, min: 0.0, value: ((z - owner.m_origin.Z) / cell.Z));
            var x0 = Math.Min(val1: ((int)lx), val2: (cellsX - 1));
            var y0 = Math.Min(val1: ((int)ly), val2: (cellsY - 1));
            var z0 = Math.Min(val1: ((int)lz), val2: (cellsZ - 1));
            var fx = ((float)(lx - x0));
            var fy = ((float)(ly - y0));
            var fz = ((float)(lz - z0));
            var sum = Vector3.Zero;

            for (var corner = 0; (corner < 8); corner++) {
                var dx = corner & 1;
                var dy = (corner >> 1) & 1;
                var dz = (corner >> 2) & 1;
                var weight = CornerWeight(corner: corner, u: fx, v: fy, w: fz);

                if (weight != 0f) {
                    sum += (owner.FineGradient(x: (x0 + dx), y: (y0 + dy), z: (z0 + dz)) * weight);
                }
            }

            var length = sum.Length();

            if (!(length > 1.0e-12f)) {
                (nx, ny, nz) = (0.0, 0.0, 0.0);

                return false;
            }

            sum /= length;
            (nx, ny, nz) = (sum.X, sum.Y, sum.Z);

            return true;
        }
    }
}
