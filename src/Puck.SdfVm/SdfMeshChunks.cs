using Puck.Abstractions.Jobs;
using System.Numerics;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SdfVm;

/// <summary>Merges a static contour's planar regions, then partitions it along existing edges before collapse. Every piece's
/// open edges stay fixed through collapse, including every collinear seam vertex, so independently chosen levels
/// meet edge for edge. No new surface or clipping plane is introduced.</summary>
public static class SdfMeshChunks {
    /// <summary>The initial side of a spatial bin in metres. Triangles belong to their centroid's bin. A dense
    /// bin can split further before collapse. Every piece includes its triangles' complete extent.</summary>
    public const float Side = 8f;
    /// <summary>The contour triangles past which one static shape's mesh is chunked as a union's is, so its collapse
    /// runs in pieces at once rather than on one worker for seconds. Below it a chunk's locked seams would only
    /// add triangles to its coarser levels (a terrain sector's first level tripled).</summary>
    public const int WholeTriangles = 131_072;
    /// <summary>The most chunks one mesh is cut into: a mesh that would fill more bins of <see cref="Side"/> takes bins of
    /// twice the side, until it fills no more.</summary>
    public const int MostChunks = 64;

    /// <summary>Merges a static group's planar regions before introducing spatial seams, then levels its pieces at once
    /// when it spans more than one chunk.</summary>
    /// <param name="mesh">The contour, with its actual bake cell.</param>
    /// <param name="preserveFeatures">Whether coarser levels limit crease and material-edge error to the largest bake-cell dimension divided by 8.</param>
    /// <param name="owner">The workspace owner charged for the merge's, the binning's and each collapse's tables, or <see langword="null"/> for none.</param>
    /// <returns>The merged mesh, holding independently levelled chunks when larger than one chunk.</returns>
    /// <param name="allocator">The native allocator the merge's, the binning's and each collapse's lists come from, so a background bake's scratch never reaches the collector, or <see langword="null"/> to rent them.</param>
    public static SdfMesh Bake(SdfMesh mesh, bool preserveFeatures = false, IAllocationObserver? owner = null, IAllocator? allocator = null) {
        var pieces = Split(allocator: allocator, mesh: mesh, owner: owner);

        PoolFork.Run(partitions: pieces.Count, body: part => pieces.Level(allocator: allocator, owner: owner, part: part, preserveFeatures: preserveFeatures));

        return pieces.Join();
    }

    /// <summary>Merges a static group's planar regions and cuts the merged surface into the pieces <see cref="Bake"/>
    /// levels, without levelling any: a caller levels each piece (<see cref="Pieces.Level"/>), on whatever thread, then
    /// joins them (<see cref="Pieces.Join"/>), and the joined mesh is <see cref="Bake"/>'s, whichever order the pieces
    /// were levelled in.</summary>
    /// <param name="mesh">The contour, with its actual bake cell.</param>
    /// <param name="owner">The workspace owner charged for the merge's and the binning's tables, or <see langword="null"/>
    /// for none.</param>
    /// <param name="allocator">The native allocator the merge's and the binning's lists come from, or
    /// <see langword="null"/> to rent them.</param>
    /// <returns>The pieces, in first-encounter order of the initial bins, then low side before high within a
    /// divided bin. A mesh with no triangles or only one piece keeps the whole merged surface.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static Pieces Split(SdfMesh mesh, IAllocationObserver? owner = null, IAllocator? allocator = null) {
        using var splitting = BeginSplit(allocator: allocator, mesh: mesh, owner: owner);

        while (!splitting.Advance(budget: WorkBudget.Unbounded)) { }

        return splitting.Take();
    }
    /// <summary>Begins <see cref="Split"/> as resumable work, which reads nothing until its first step: each
    /// <see cref="Splitting.Advance"/> runs it on from where the last stopped, and once one answers <see langword="true"/>,
    /// <see cref="Splitting.Take"/> returns <see cref="Split"/>'s pieces bit for bit, whatever budgets cut it.</summary>
    /// <param name="mesh">The contour, with its actual bake cell.</param>
    /// <param name="owner">The workspace owner charged for the merge's and the binning's tables, or <see langword="null"/>
    /// for none.</param>
    /// <param name="allocator">The native allocator the merge's and the binning's lists come from, or
    /// <see langword="null"/> to rent them.</param>
    /// <returns>The split, which its caller disposes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> is <see langword="null"/>.</exception>
    public static Splitting BeginSplit(SdfMesh mesh, IAllocationObserver? owner = null, IAllocator? allocator = null) {
        ArgumentNullException.ThrowIfNull(mesh);

        return new Splitting(allocator: allocator, mesh: mesh, owner: owner);
    }

    // A bin's key: its three cell coordinates, each biased into 21 bits.
    private static long BinKey(int x, int y, int z) {
        const int Bias = (1 << 20);
        const long Mask = 0x1F_FFFFL;

        return (((((long)(x + Bias)) & Mask) << 42) | ((((long)(y + Bias)) & Mask) << 21) | (((long)(z + Bias)) & Mask));
    }

    /// <summary>
    /// A split (<see cref="Split"/>) run in steps (<see cref="IResumableWork"/>): first its merge
    /// (<see cref="SdfMeshPlanarMerge.Merging"/>), then its binning. Its cursor, its tables (native, in its own workspace)
    /// and its partial pieces are its own between steps, which never overlap and may run on different threads; it holds the
    /// merged mesh's planes from the merge's end to its own. It resumes where its merge does, between its phases, and
    /// inside each loop over the merged mesh's triangles and each piece's. An exception a step throws is the one
    /// <see cref="Split"/> throws, and the split is then only disposed.
    /// </summary>
    public sealed class Splitting : IResumableWork, IDisposable {
        // The split's phases, in order: the merge; each triangle binned; each bin's triangles counted and ordered; each
        // bin's vertices counted; and each piece filled in.
        private enum Phase : byte { Merge, Bins, Counted, Ordered, Bounds, Histogram, Partition, Append, Vertices, Filled, Ended }

        private readonly SdfMesh m_input;
        private readonly IAllocationObserver? m_owner;
        private readonly IAllocator? m_allocator;
        private Phase m_phase;
        private int m_cursor;
        private bool m_stepping;
        private bool m_disposed;
        private SdfMeshPlanarMerge.Merging? m_merging;
        private RentedScope? m_scope;
        // The merged mesh, whose need the split holds across its steps (SdfMesh.Held lives one call), and its planes.
        private SdfMesh m_mesh;
        private SdfMesh? m_held;
        private ReadOnlyMemory<Vector3> m_positions;
        private ReadOnlyMemory<Vector3> m_normals;
        private ReadOnlyMemory<uint> m_indices;
        private ReadOnlyMemory<uint> m_materials;
        // The binning: the mesh's low corner and the bins' side, each bin by key and each triangle's bin.
        private Vector3 m_low;
        private float m_side;
        private OwnedLongMap<int> m_bins = null!;
        private OwnedBuffer<int> m_binOf = null!;
        // Each bin's triangles, in triangle order: its first triangle's place in `m_order` is m_starts[bin]; and how many
        // of each it has filled.
        private int m_parts;
        private OwnedBuffer<int> m_starts = null!;
        private OwnedBuffer<int> m_order = null!;
        private OwnedBuffer<int> m_filledTo = null!;
        // A second cut is worthwhile when the two halves average a whole mesh each.
        // Each axis has a centroid histogram and a difference table of triangles crossing
        // each possible cut. A cut crossing fewer faces locks fewer vertices at coarse levels.
        private const int DenseTriangles = 2 * WholeTriangles;
        private const int Buckets = 64;
        private OwnedBuffer<(int Count, int Crossing)> m_histogram = null!;
        private Vector3 m_minimum, m_maximum;
        private int m_axis, m_cut, m_lower;
        // Each bin's vertices and their sum, the piece each vertex was last met in, and the piece under way.
        private OwnedBuffer<int> m_vertexCounts = null!;
        private OwnedBuffer<int> m_seen = null!;
        private int m_vertexCount;
        private int m_part;
        // The joined planes, the pieces, each vertex's number in its piece, the mesh's sites and each site's first joined
        // vertex, the vertices and triangles of the pieces filled, and the piece being filled: its indices, its sites, its
        // vertices so far and whether its planes are rented.
        private Memory<Vector3> m_joinedPositions;
        private Memory<Vector3> m_joinedNormals;
        private Memory<uint> m_joinedIndices;
        private Memory<uint> m_joinedMaterials;
        private SdfMesh[] m_chunks = [];
        private OwnedBuffer<int> m_localOf = null!;
        private ReadOnlyMemory<int> m_sourceSites;
        private OwnedBuffer<int> m_siteOf = null!;
        private int m_vertexBase;
        private int m_triangleBase;
        private Memory<uint> m_localIndices;
        private Memory<int> m_localSites;
        private int m_count;
        private bool m_open;
        private SdfMesh.Construction? m_check;
        private Pieces? m_pieces;

        internal Splitting(SdfMesh mesh, IAllocationObserver? owner, IAllocator? allocator) {
            m_input = mesh;
            m_mesh = mesh;
            m_owner = owner;
            m_allocator = allocator;
        }

        /// <inheritdoc/>
        /// <exception cref="ObjectDisposedException">The split was disposed before it ended.</exception>
        /// <exception cref="InvalidOperationException">An earlier step threw.</exception>
        public bool Advance(WorkBudget budget) {
            if (m_pieces is not null) { return true; }
            ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
            if (m_stepping) { throw new InvalidOperationException(message: "A step of the split threw, so it can only be disposed."); }
            // Stands while the step runs, and so after a step that throws.
            m_stepping = true;
            while (m_phase != Phase.Ended) {
                if (!Step(budget: budget)) { break; }
                if ((m_phase != Phase.Ended) && budget.Spent) { break; }
            }
            m_stepping = false;

            return (m_phase == Phase.Ended);
        }
        /// <summary>Returns the pieces, once <see cref="Advance"/> has answered <see langword="true"/>: what
        /// <see cref="Split"/> returns, which disposing the split leaves as they are.</summary>
        /// <returns>The pieces.</returns>
        /// <exception cref="InvalidOperationException">The split has not ended.</exception>
        public Pieces Take() => (m_pieces ?? throw new InvalidOperationException(message: "The split has not ended."));
        /// <summary>Releases the split's workspace, its merge's and its hold on the merged mesh's planes; the pieces, once
        /// taken, live on.</summary>
        public void Dispose() {
            m_disposed = true;
            Release();
        }

        // Runs the phase under way until it ends and the next is entered (true), or stops at one of its resume points.
        private bool Step(WorkBudget budget) => m_phase switch {
            Phase.Merge => Merge(budget: budget),
            Phase.Bins => Bins(budget: budget),
            Phase.Counted => Counted(budget: budget),
            Phase.Ordered => Ordered(budget: budget),
            Phase.Bounds => Bounds(budget),
            Phase.Histogram => Histogram(budget),
            Phase.Partition => Partition(budget),
            Phase.Append => Append(budget),
            Phase.Vertices => Vertices(budget: budget),
            Phase.Filled => Filled(budget: budget),
            _ => true,
        };
        // Enters a phase at the start of its loop.
        private bool Enter(Phase phase) {
            m_phase = phase;
            m_cursor = 0;

            return true;
        }
        // Ends the split with its pieces, releasing its workspace.
        private bool End(Pieces pieces) {
            m_pieces = pieces;
            Release();

            return Enter(phase: Phase.Ended);
        }
        private void Release() {
            m_merging?.Dispose();
            m_merging = null;
            if (m_held is { } held) {
                m_held = null;
                held.Unneed();
            }
            m_scope?.Dispose();
            m_scope = null;
        }

        // A split introduces open edges that must remain fixed for independent levels. Merge the original planar surface
        // first, so a flat face does not retain an artificial row of contour vertices at every spatial seam.
        private bool Merge(WorkBudget budget) {
            m_merging ??= SdfMeshPlanarMerge.BeginMerge(allocator: m_allocator, mesh: m_input, owner: m_owner);
            if (!m_merging.Advance(budget: budget)) { return false; }

            var mesh = m_merging.Take();

            m_merging.Dispose();
            m_merging = null;
            m_mesh = mesh;
            if (mesh.TriangleCount == 0) { return End(pieces: new Pieces(whole: mesh)); }

            // The binning reads the merged mesh's planes under a need held past this step, until Release.
            var held = mesh.Hold();

            m_held = mesh;
            (m_positions, m_normals, m_indices, m_materials) = (held.Positions, held.Normals, held.Indices, held.TriangleMaterials);
            m_low = mesh.PositionLow;

            var size = (mesh.PositionHigh - m_low);

            if (mesh.TriangleCount <= DenseTriangles && VectorFunctions.MaxComponent(value: size) <= Side) { return End(pieces: new Pieces(whole: mesh)); }
            m_scope = new RentedScope(allocator: m_allocator, owner: m_owner);
            m_bins = m_scope.LongMap<int>(capacity: MostChunks);
            m_binOf = m_scope.Buffer<int>(length: mesh.TriangleCount);
            m_side = Side;
            m_bins.Clear();

            return Enter(phase: Phase.Bins);
        }
        // A mesh spread wider than MostChunks bins (the world group's far ground) takes bins of twice the side until it fills
        // no more: at 8 m it split into 160,000 draws, and every pass culls and levels each. A bin is numbered as its first
        // triangle is met, and m_binOf names each triangle's bin; a side that overfills starts the triangles again.
        private bool Bins(WorkBudget budget) {
            var positions = m_positions.Span;
            var indices = m_indices.Span;
            var triangleCount = m_mesh.TriangleCount;
            var done = 0;

            while (m_cursor < triangleCount) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Medium)) { return false; }

                var triangle = m_cursor++;
                var centre = (Centroid(triangle, indices, positions) - m_low) / m_side;
                var key = BinKey(x: ((int)MathF.Floor(x: centre.X)), y: ((int)MathF.Floor(x: centre.Y)), z: ((int)MathF.Floor(x: centre.Z)));

                if (!m_bins.TryGetValue(key: key, value: out var bin)) {
                    if (m_bins.Count >= MostChunks) {
                        m_side *= 2f;
                        m_bins.Clear();
                        m_cursor = 0;
                        continue;
                    }
                    bin = m_bins.Count;
                    m_bins.Add(key: key, value: bin);
                }
                m_binOf[triangle] = bin;
            }
            if (m_bins.Count == 1 && triangleCount <= DenseTriangles) { return End(pieces: new Pieces(whole: m_mesh)); }
            m_parts = m_bins.Count;
            var capacity = triangleCount > DenseTriangles ? MostChunks : m_parts;
            m_starts = m_scope!.Buffer<int>(capacity + 1, clear: true);
            m_order = m_scope.Buffer<int>(length: triangleCount);

            return Enter(phase: Phase.Counted);
        }
        private bool Counted(WorkBudget budget) {
            var triangleCount = m_mesh.TriangleCount;
            var done = 0;

            while (m_cursor < triangleCount) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }
                m_starts[(m_binOf[m_cursor++] + 1)]++;
            }
            for (var part = 0; (part < m_parts); part++) { m_starts[(part + 1)] += m_starts[part]; }
            m_filledTo = m_scope!.Buffer<int>(m_starts.Length - 1, clear: true);

            return Enter(phase: Phase.Ordered);
        }
        private bool Ordered(WorkBudget budget) {
            var triangleCount = m_mesh.TriangleCount;
            var done = 0;

            while (m_cursor < triangleCount) {
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                var triangle = m_cursor++;
                var part = m_binOf[triangle];

                m_order[(m_starts[part] + m_filledTo[part]++)] = triangle;
            }
            return Balance();
        }

        private static Vector3 Centroid(int triangle, ReadOnlySpan<uint> indices, ReadOnlySpan<Vector3> positions) {
            var start = 3 * triangle;
            return (positions[(int)indices[start]] + positions[(int)indices[start + 1]] + positions[(int)indices[start + 2]]) / 3f;
        }

        // One large bin can keep a single worker busy long after its peers finish. Spend the
        // remaining piece slots on the heaviest runs first. The offsets delimit each run even
        // when an indivisible run has had its remaining demand (m_filledTo) set to zero.
        private bool Balance() {
            if (m_parts < MostChunks) {
                var largest = DenseTriangles;
                for (var part = 0; part < m_parts; part++) {
                    if (m_filledTo[part] <= largest) { continue; }
                    largest = m_filledTo[part];
                    m_part = part;
                }
                if (largest > DenseTriangles) {
                    m_minimum = new(float.PositiveInfinity);
                    m_maximum = new(float.NegativeInfinity);
                    return Enter(Phase.Bounds);
                }
            }
            if (m_parts == 1) { return End(new Pieces(m_mesh)); }
            m_vertexCounts = m_scope!.Buffer<int>(length: m_parts, clear: true);
            m_seen = m_scope.Buffer<int>(length: m_positions.Length, clear: true);
            m_vertexCount = 0;
            m_part = 0;

            return Enter(phase: Phase.Vertices);
        }
        private bool Bounds(WorkBudget budget) {
            var positions = m_positions.Span;
            var indices = m_indices.Span;
            var start = m_starts[m_part];
            var done = 0;
            while (m_cursor < m_filledTo[m_part]) {
                if (SdfMeshSteps.Stops(ref done, SdfMeshSteps.Small, budget)) { return false; }
                var point = Centroid(m_order[start + m_cursor++], indices, positions);
                m_minimum = Vector3.Min(m_minimum, point);
                m_maximum = Vector3.Max(m_maximum, point);
            }
            m_histogram ??= m_scope!.Buffer<(int, int)>(3 * Buckets);
            m_histogram.GetSpan().Clear();
            return Enter(Phase.Histogram);
        }
        private bool Histogram(WorkBudget budget) {
            var positions = m_positions.Span;
            var indices = m_indices.Span;
            var start = m_starts[m_part];
            var count = m_filledTo[m_part];
            var done = 0;
            Span<double> scale = stackalloc double[3];
            for (var axis = 0; axis < 3; axis++) {
                var width = (double)m_maximum[axis] - m_minimum[axis];
                scale[axis] = width > 0 && double.IsFinite(width) ? Buckets / width : 0;
            }
            while (m_cursor < count) {
                if (SdfMeshSteps.Stops(ref done, SdfMeshSteps.Medium, budget)) { return false; }
                var first = 3 * m_order[start + m_cursor];
                var a = positions[(int)indices[first]];
                var b = positions[(int)indices[first + 1]];
                var c = positions[(int)indices[first + 2]];
                var centre = (a + b + c) / 3f;
                var low = Vector3.Min(a, Vector3.Min(b, c));
                var high = Vector3.Max(a, Vector3.Max(b, c));
                var packed = 0;
                for (var axis = 0; axis < 3; axis++) {
                    if (scale[axis] == 0) { continue; }
                    var firstBucket = axis * Buckets;
                    var origin = m_minimum[axis];
                    var bin = Bucket(centre[axis], origin, scale[axis]);
                    packed |= bin << (axis * 8);
                    m_histogram[firstBucket + bin].Count++;
                    var from = Bucket(low[axis], origin, scale[axis]);
                    var to = Bucket(high[axis], origin, scale[axis]);
                    if (from == to) { continue; }
                    m_histogram[firstBucket + from].Crossing++;
                    m_histogram[firstBucket + to].Crossing--;
                }
                m_binOf[m_cursor++] = packed;
            }
            // Within a 40:60 balance prefer the fewest crossed triangles. If equal centroid
            // groups prevent that balance, take the nearest possible split without separating them.
            var best = (Excess: count, Crossing: count, Difference: count);
            for (var axis = 0; axis < 3; axis++) {
                var lower = 0;
                var crossing = 0;
                for (var bucket = 0; bucket < Buckets - 1; bucket++) {
                    var row = m_histogram[axis * Buckets + bucket];
                    lower += row.Count;
                    crossing += row.Crossing;
                    if (lower == 0 || lower == count) { continue; }
                    var difference = Math.Abs(lower - (count - lower));
                    var score = (Math.Max(0, difference - count / 5), crossing, difference);
                    if (score.CompareTo(best) >= 0) { continue; }
                    best = score;
                    m_axis = axis;
                    m_cut = bucket;
                }
            }
            if (best.Difference == count) {
                m_filledTo[m_part] = 0;
                return Balance();
            }
            m_lower = 0;
            return Enter(Phase.Partition);
        }
        private static int Bucket(float value, double origin, double scale) =>
            (int)Math.Clamp((value - origin) * scale, 0, Buckets - 1);

        // Both halves keep their original triangle order. Compact the low half in place and
        // reuse the consumed bucket indices for the upper half, so no triangle-sized table grows.
        private bool Partition(WorkBudget budget) {
            var start = m_starts[m_part];
            var done = 0;
            while (m_cursor < m_filledTo[m_part]) {
                if (SdfMeshSteps.Stops(ref done, SdfMeshSteps.Small, budget)) { return false; }
                var at = m_cursor++;
                var triangle = m_order[start + at];
                if (((m_binOf[at] >> (8 * m_axis)) & 255) <= m_cut) { m_order[start + m_lower++] = triangle; }
                else { m_binOf[at - m_lower] = triangle; }
            }
            return Enter(Phase.Append);
        }
        private bool Append(WorkBudget budget) {
            var start = m_starts[m_part] + m_lower;
            var upper = m_filledTo[m_part] - m_lower;
            if (!SdfMeshSteps.Copy<int>(m_binOf.AsSpan(0, upper), m_order.AsSpan(start, upper), ref m_cursor, budget)) { return false; }

            var at = m_part + 1;
            m_starts.AsSpan(at, m_parts + 1 - at).CopyTo(m_starts.AsSpan(at + 1));
            m_filledTo.AsSpan(at, m_parts - at).CopyTo(m_filledTo.AsSpan(at + 1));
            m_starts[at] = start;
            m_filledTo[m_part] = m_lower;
            m_filledTo[at] = upper;
            m_parts++;
            return Balance();
        }
        // Counts each bin's vertices, bin by bin, the cursor running over the order (each bin's triangles in turn).
        private bool Vertices(WorkBudget budget) {
            var indices = m_indices.Span;
            var done = 0;

            while (m_part < m_parts) {
                if (m_cursor >= m_starts[(m_part + 1)]) {
                    m_vertexCount += m_vertexCounts[m_part];
                    m_part++;
                    continue;
                }
                if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }
                foreach (var index in indices.Slice(3 * m_order[m_cursor++], 3)) {
                    var source = (int)index;
                    if (m_seen[source] == m_part + 1) { continue; }
                    m_seen[source] = m_part + 1;
                    m_vertexCounts[m_part]++;
                }
            }

            var mesh = m_mesh;

            m_joinedPositions = SdfMeshStorage.WritePlane<Vector3>(mesh.Products, m_vertexCount);
            m_joinedNormals = SdfMeshStorage.WritePlane<Vector3>(mesh.Products, m_normals.IsEmpty ? 0 : m_vertexCount);
            m_joinedIndices = SdfMeshStorage.WritePlane<uint>(mesh.Products, m_indices.Length);
            m_joinedMaterials = SdfMeshStorage.WritePlane<uint>(mesh.Products, m_materials.Length);
            m_chunks = new SdfMesh[m_parts];
            m_localOf = m_scope!.Buffer<int>(length: m_positions.Length);
            m_sourceSites = mesh.Sites(m_scope);
            m_siteOf = m_scope.Buffer<int>(length: m_positions.Length);
            m_siteOf.GetSpan().Fill(value: -1);
            m_seen.GetSpan().Clear();
            m_vertexBase = 0;
            m_triangleBase = 0;
            m_part = 0;
            m_open = false;

            return Enter(phase: Phase.Filled);
        }
        // Fills each piece in, piece by piece: its planes are rented as it opens, and it is made once its triangles are in.
        private bool Filled(WorkBudget budget) {
            var mesh = m_mesh;
            var positions = m_positions.Span;
            var normals = m_normals.Span;
            var indices = m_indices.Span;
            var materials = m_materials.Span;
            var sourceSites = m_sourceSites.Span;
            var joinedPositions = m_joinedPositions.Span;
            var joinedNormals = m_joinedNormals.Span;
            var joinedIndices = m_joinedIndices.Span;
            var joinedMaterials = m_joinedMaterials.Span;
            var done = 0;

            while (m_part < m_parts) {
                var part = m_part;
                var binTriangles = (m_starts[(part + 1)] - m_starts[part]);

                if (!m_open) {
                    m_localIndices = SdfMeshStorage.WritePlane<uint>(mesh.Products, 3 * binTriangles);
                    m_localSites = SdfMeshStorage.WritePlane<int>(mesh.Products, m_vertexCounts[part]);
                    m_count = 0;
                    m_cursor = 0;
                    m_open = true;
                }

                var localIndices = m_localIndices.Span;
                var localSites = m_localSites.Span;

                while (m_cursor < binTriangles) {
                    if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: SdfMeshSteps.Small)) { return false; }

                    var at = m_cursor++;
                    var triangle = m_order[(m_starts[part] + at)];
                    if (joinedMaterials.Length > 0) { joinedMaterials[m_triangleBase + at] = materials[triangle]; }
                    for (var corner = 0; corner < 3; corner++) {
                        var source = (int)indices[3 * triangle + corner];
                        if (m_seen[source] != part + 1) {
                            m_seen[source] = part + 1;
                            m_localOf[source] = m_count;
                            var vertex = m_vertexBase + m_count;
                            ref var site = ref m_siteOf[sourceSites[source]];
                            if (site < m_vertexBase) { site = vertex; }
                            localSites[m_count++] = site - m_vertexBase;
                            joinedPositions[vertex] = positions[source];
                            if (joinedNormals.Length > 0) { joinedNormals[vertex] = normals[source]; }
                        }
                        localIndices[3 * at + corner] = (uint)m_localOf[source];
                        joinedIndices[3 * (m_triangleBase + at) + corner] = (uint)(m_vertexBase + m_localOf[source]);
                    }
                }
                m_check ??= new SdfMesh.Construction(
                    m_joinedPositions.Slice(m_vertexBase, m_count), m_localIndices,
                    m_joinedNormals.Length == 0 ? default : m_joinedNormals.Slice(m_vertexBase, m_count),
                    m_joinedMaterials.Length == 0 ? default : m_joinedMaterials.Slice(m_triangleBase, binTriangles));
                if (!m_check.Advance(budget)) { return false; }
                m_chunks[part] = new SdfMesh(m_check) {
                    Products = mesh.Products?.Child(), BakeCell = mesh.BakeCell, BakedSites = m_localSites, VertexGrid = mesh.VertexGrid,
                };
                m_check = null;
                m_vertexBase += m_count;
                m_triangleBase += binTriangles;
                m_part++;
                m_open = false;
            }

            m_check ??= new SdfMesh.Construction(m_joinedPositions, m_joinedIndices, m_joinedNormals, m_joinedMaterials);
            if (!m_check.Advance(budget)) { return false; }
            return End(pieces: new Pieces(chunks: m_chunks, joined: new SdfMesh(m_check) {
                Products = mesh.Products, BakeCell = mesh.BakeCell, VertexGrid = mesh.VertexGrid,
            }));
        }
    }

    /// <summary>
    /// One piece's levelling (<see cref="Pieces.Level"/>) run in steps (<see cref="IResumableWork"/>): the piece's
    /// <see cref="SdfMeshCollapse.Levelling"/>, whose resume points, exceptions and disposal are its own, and which writes
    /// the levelled piece into its slot in the step it ends. Made by <see cref="Pieces.BeginLevel"/>; distinct pieces'
    /// levellings may step on different threads at once.
    /// </summary>
    public sealed class PieceLevelling : IResumableWork, IDisposable {
        private readonly Pieces m_pieces;
        private readonly int m_part;
        private readonly SdfMeshCollapse.Levelling m_levelling;
        private bool m_placed;

        internal PieceLevelling(Pieces pieces, int part, SdfMeshCollapse.Levelling levelling) {
            m_pieces = pieces;
            m_part = part;
            m_levelling = levelling;
        }

        /// <inheritdoc/>
        /// <remarks>Once it answers <see langword="true"/> the piece is levelled in its slot, as <see cref="Pieces.Level"/>
        /// leaves it.</remarks>
        /// <exception cref="ObjectDisposedException">The levelling was disposed before it ended.</exception>
        /// <exception cref="InvalidOperationException">An earlier step threw.</exception>
        public bool Advance(WorkBudget budget) {
            if (m_placed) { return true; }
            if (!m_levelling.Advance(budget: budget)) { return false; }
            m_pieces.Place(levelled: m_levelling.Take(), part: m_part);
            m_placed = true;

            return true;
        }
        /// <summary>Releases the piece's levelling; a piece already placed stays levelled.</summary>
        public void Dispose() => m_levelling.Dispose();
    }

    /// <summary>A merged surface cut into pieces that are levelled independently (<see cref="Split"/>): each piece's open
    /// edges stay fixed through its collapse, so the pieces' levels meet edge for edge whichever thread levels each and in
    /// whatever order. A piece is levelled once (<see cref="Level"/>); the pieces are joined once every one is
    /// (<see cref="Join"/>). Distinct pieces may be levelled on different threads at once.</summary>
    public sealed class Pieces {
        private readonly SdfMesh[] m_pieces;
        // The pieces' merged surface as one mesh, whose attributes the pieces view in order and which takes the levelled
        // pieces as its chunks; null for one whole piece.
        private readonly SdfMesh? m_joined;
        private readonly int[] m_vertexCounts;

        internal Pieces(SdfMesh whole) {
            m_pieces = [whole];
            m_vertexCounts = [whole.VertexCount];
        }
        internal Pieces(SdfMesh[] chunks, SdfMesh joined) {
            m_pieces = chunks;
            m_joined = joined;
            m_vertexCounts = [.. chunks.Select(selector: static chunk => chunk.VertexCount)];
        }

        /// <summary>Gets the number of pieces, at least one.</summary>
        public int Count => m_pieces.Length;

        /// <summary>Gets a piece's triangle count, before or after it is levelled (levels keep a piece's own triangles).</summary>
        /// <param name="part">The piece, from zero below <see cref="Count"/>.</param>
        /// <returns>The triangle count.</returns>
        public int TriangleCount(int part) => m_pieces[part].TriangleCount;

        /// <summary>Levels one piece in place (<see cref="SdfMeshCollapse.Levels"/>).</summary>
        /// <param name="part">The piece, from zero below <see cref="Count"/>; each is levelled once.</param>
        /// <param name="preserveFeatures">Whether coarser levels limit crease and material-edge error to the largest bake-cell
        /// dimension divided by 8.</param>
        /// <param name="owner">The workspace owner charged for the collapse's tables, or <see langword="null"/> for none.</param>
        /// <param name="allocator">The native allocator the collapse's lists come from, or <see langword="null"/> to rent
        /// them.</param>
        public void Level(int part, bool preserveFeatures = false, IAllocationObserver? owner = null, IAllocator? allocator = null) {
            using var levelling = BeginLevel(allocator: allocator, owner: owner, part: part, preserveFeatures: preserveFeatures);

            while (!levelling.Advance(budget: WorkBudget.Unbounded)) { }
        }
        /// <summary>Begins levelling one piece (<see cref="Level"/>) as resumable work, which reads nothing until its first
        /// step and writes the levelled piece into its slot in the step it ends.</summary>
        /// <param name="part">The piece, from zero below <see cref="Count"/>; each is levelled once.</param>
        /// <param name="preserveFeatures">Whether coarser levels limit crease and material-edge error to the largest bake-cell
        /// dimension divided by 8.</param>
        /// <param name="owner">The workspace owner charged for the collapse's tables, or <see langword="null"/> for none.</param>
        /// <param name="allocator">The native allocator the collapse's lists come from, or <see langword="null"/> to rent
        /// them.</param>
        /// <returns>The piece's levelling, which its caller disposes.</returns>
        public PieceLevelling BeginLevel(int part, bool preserveFeatures = false, IAllocationObserver? owner = null, IAllocator? allocator = null) =>
            new(levelling: SdfMeshCollapse.BeginLevels(allocator: allocator, mesh: m_pieces[part], owner: owner, preserveFeatures: preserveFeatures), part: part, pieces: this);
        // Writes a levelled piece into its slot: a chunk's sites are its split's, which no later reader of a joined piece
        // needs.
        internal void Place(int part, SdfMesh levelled) => m_pieces[part] = ((m_joined is null) ? levelled : (levelled with { BakedSites = null }));

        /// <summary>Returns the levelled surface: the whole piece itself, or the chunks as one mesh whose
        /// <see cref="SdfMesh.Chunks"/> are the pieces in order. Called once every piece is levelled.</summary>
        /// <returns>The levelled mesh.</returns>
        public SdfMesh Join() {
            SdfMesh? result = null;
            foreach (var _ in JoinSteps(mesh => result = mesh)) { }
            return result!;
        }

        internal IEnumerable<bool> JoinSteps(Action<SdfMesh> complete) {
            if (m_joined is not { } joined) { complete(m_pieces[0]); yield break; }
            // A chunk whose levels made vertices holds them past its own, and a clustered chunk holds its own triangles in
            // its clusters' order (SdfMeshCollapse), so the joined mesh is joined again from the chunks, keeping them views
            // of its attributes in order.
            for (var part = 0; (part < m_pieces.Length); part++) {
                if ((m_pieces[part].VertexCount != m_vertexCounts[part]) || (m_pieces[part].Clusters is not null)) {
                    var low = joined.PositionLow;
                    var high = joined.PositionHigh;
                    for (var i = 0; i < m_pieces.Length; i++) {
                        if ((i & 1023) == 1023) { yield return false; }
                        low = Vector3.Min(low, m_pieces[i].PositionLow);
                        high = Vector3.Max(high, m_pieces[i].PositionHigh);
                    }
                    foreach (var _ in SdfMeshChunks.JoinSteps(m_pieces, joined.Products, joined.GridFor(low, high), complete)) { yield return false; }
                    yield break;
                }
            }
            complete(joined with { Chunks = m_pieces });
        }
    }

    /// <summary>Joins chunks' merged surfaces for whole-group queries. Only chunks are stored and drawn; the joined
    /// arrays are a CPU query view, never another resident GPU mesh. The joined mesh holds the vertex and triangle
    /// attributes once: its chunks are views of its positions, normals and triangle materials, in order, each keeping its
    /// own indices and levels, and a native copy keeps that sharing and drops the joined indices
    /// (<see cref="SdfMesh.StorageBytes"/>, <see cref="SdfMesh.Held.Indices"/>).</summary>
    /// <param name="chunks">The nonempty list of chunks, none of them skinned.</param>
    /// <param name="products">The transient result's owner, or null for a managed result.</param>
    /// <param name="grid">The vertex grid the chunks were coded on, the whole mesh's, which the mesh and every view
    /// carry; or <see langword="null"/> for chunks not yet coded, whose joined mesh takes its own box.</param>
    /// <returns>The whole-group mesh.</returns>
    public static SdfMesh Join(IReadOnlyList<SdfMesh> chunks, RentedScope? products = null, SdfMeshVertexGrid? grid = null) {
        SdfMesh? result = null;
        foreach (var _ in JoinSteps(chunks, products, grid, mesh => result = mesh)) { }
        return result!;
    }

    private static IEnumerable<bool> JoinSteps(IReadOnlyList<SdfMesh> chunks, RentedScope? products, SdfMeshVertexGrid? grid, Action<SdfMesh> complete) {
        ArgumentNullException.ThrowIfNull(chunks);
        if (chunks.Count == 0) { throw new ArgumentException(message: "A chunked mesh needs chunks.", paramName: nameof(chunks)); }
        var vertices = chunks.Sum(selector: static chunk => chunk.VertexCount);
        var triangles = chunks.Sum(selector: static chunk => chunk.TriangleCount);
        var positions = SdfMeshStorage.WritePlane<Vector3>(products, vertices);
        var normals = SdfMeshStorage.WritePlane<Vector3>(products, chunks[0].HasNormals ? vertices : 0);
        var indices = SdfMeshStorage.WritePlane<uint>(products, 3 * triangles);
        var materials = SdfMeshStorage.WritePlane<uint>(products, chunks[0].HasTriangleMaterials ? triangles : 0);
        var chunkIndices = new ReadOnlyMemory<uint>[chunks.Count];
        var vertex = 0;
        var triangle = 0;

        for (var at = 0; (at < chunks.Count); at++) {
            var chunk = chunks[at];
            var held = chunk.Hold();
            try {
                var own = held.Indices;
                var points = held.Positions;
                var directions = held.Normals;
                var colors = held.TriangleMaterials;
                for (var start = 0; start < points.Length; start += 4096) {
                    var count = Math.Min(points.Length - start, 4096);
                    points.Span.Slice(start, count).CopyTo(positions.Span[(vertex + start)..]);
                    if (!normals.IsEmpty) { directions.Span.Slice(start, count).CopyTo(normals.Span[(vertex + start)..]); }
                    yield return false;
                }
                for (var index = 0; index < own.Length; index++) {
                    if ((index & 4095) == 4095) { yield return false; }
                    indices.Span[3 * triangle + index] = own.Span[index] + (uint)vertex;
                }
                if (!materials.IsEmpty) { colors.Span.CopyTo(materials.Span[triangle..]); }
                chunkIndices[at] = own;
            } finally { chunk.Unneed(); }
            vertex += chunk.VertexCount;
            triangle += chunk.TriangleCount;
        }
        var views = new SdfMesh[chunks.Count];

        vertex = 0;
        triangle = 0;
        for (var index = 0; (index < views.Length); index++) {
            var chunk = chunks[index];

            var check = new SdfMesh.Construction(
                positions: positions.Slice(start: vertex, length: chunk.VertexCount),
                indices: chunkIndices[index],
                normals: ((normals.Length == 0) ? default : normals.Slice(start: vertex, length: chunk.VertexCount)),
                triangleMaterials: ((materials.Length == 0) ? default : materials.Slice(start: triangle, length: chunk.TriangleCount)));
            foreach (var _ in check.Check()) { yield return false; }
            views[index] = new SdfMesh(check) {
                Products = products,
                BakeCell = chunk.BakeCell,
                Clusters = chunk.Clusters,
                Levels = chunk.Levels,
                VertexGrid = (grid ?? chunk.VertexGrid),
            };
            vertex += chunk.VertexCount;
            triangle += chunk.TriangleCount;
        }

        var full = new SdfMesh.Construction(positions, indices, normals, materials);
        foreach (var _ in full.Check()) { yield return false; }
        var joined = new SdfMesh(full) { Products = products, BakeCell = chunks[0].BakeCell, Chunks = views };

        complete((grid is { } coded) ? (joined with { VertexGrid = coded }) : joined);
    }
}
