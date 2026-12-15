using Puck.Maths;
using Puck.SignedDistance;
using System.Diagnostics.CodeAnalysis;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;
using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

/// <summary>
/// The static triangles the mesh path's irradiance probes trace (<see cref="SdfMeshIrradiance"/>): every static mesh draw of
/// a frame, each triangle with its program material, under a two-level bounding volume hierarchy. Each distinct geometry (a
/// mesh's positions and indices) holds its own hierarchy in the mesh's frame, and the scene holds one over its draws' world
/// bounds, each draw carrying its transform and material base, so a ray enters a draw's geometry through its inverse
/// transform. A scene built from a previous one takes every geometry the previous scene held, its draws' and those it
/// retained (<see cref="RetainedTriangles"/>), and builds only geometry new to it, so a change of a few draws costs their
/// new geometry and the top hierarchy rather than every triangle. It answers the nearest hit along a ray and whether a ray
/// reaches a distance unblocked. Presentation only: the tracing is single-precision and nothing it answers reaches
/// simulation state.
/// </summary>
public sealed partial class SdfMeshIrradianceScene : IDisposable {
    // The claims' state word, as a publication's state word is laid out (PublishArena): its high bits say whether the scene
    // stands (clear) or was released (Released, written once by the last release), and its low bits count the claims. An
    // acquisition is one interlocked increment whose answer says both whether it took a claim and whether the scene still
    // stands, so no reader retries; one made after the release finds the mark and is refused, and the count it moved
    // under the mark is never read again. The mark sits far enough above ReleasedFloor that no count of acquisitions or
    // releases made after it brings the word below the floor.
    private long m_claims = 1L;
    private const long Released = (1L << 62);
    private const long ReleasedFloor = (1L << 61);

    private readonly SdfMeshClaims m_meshClaims;

    /// <summary>Acquires a scene claim before an independently completing reader starts: one interlocked step, which a
    /// released scene refuses.</summary>
    /// <returns>This scene, under the claim taken.</returns>
    /// <exception cref="ObjectDisposedException">The scene's last claim was already released.</exception>
    public SdfMeshIrradianceScene Acquire() {
        // An acquisition that meets a count the last release took to zero before it marked the word holds the scene: that
        // release's mark then fails, frees nothing, and this claim's release is the last. Only an acquisition no claim
        // stood under can meet one, which the contract refuses; it still never reads freed storage.
        ObjectDisposedException.ThrowIf(condition: (Interlocked.Increment(location: ref m_claims) >= ReleasedFloor), instance: this);
        return this;
    }
    /// <summary>Releases one scene claim; the last reader releases the scene's mesh claims and its share of the scene's
    /// arrays, which go back to the pool once no scene shares them.</summary>
    /// <exception cref="InvalidOperationException">More claims were released than taken.</exception>
    public void Dispose() {
        var state = Interlocked.Decrement(location: ref m_claims);

        if ((state >= ReleasedFloor) || (state < 0L)) { throw new InvalidOperationException(message: "A scene claim was released twice."); }
        // The last claim marks the word in one step that holds only while no acquisition raced it in; one that did holds
        // the scene, and its own release is the last.
        if ((state != 0L) || (Interlocked.CompareExchange(location1: ref m_claims, value: Released, comparand: 0L) != 0L)) { return; }
        m_meshClaims.Dispose();
        m_content.Release();
        foreach (var geometry in m_geometries.Values) { geometry.Release(); }
        foreach (var entry in m_retained) { entry.Value.Release(); }
    }

    internal SdfMeshIrradianceScene WithoutRetained() => ((m_retained.Count == 0) ? Acquire() : new(source: this));

    // What a GPU export of the scene holds (its draws, hierarchy and geometries): one for each built scene, and shared by a
    // scene trimmed of its retained geometry (WithoutRetained), which exports the same words. Its identity is the GPU
    // content's identity.
    private readonly Content m_content;

    /// <summary>Returns whether two scenes export the same GPU words: one is the other, or one is the other trimmed of the
    /// geometry it retained for a later build, so a scene uploaded for one serves the other without another upload.</summary>
    /// <param name="first">A scene, or <see langword="null"/>.</param>
    /// <param name="second">Another scene, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when both are non-null and share their GPU content.</returns>
    internal static bool SameGpuContent(SdfMeshIrradianceScene? first, SdfMeshIrradianceScene? second) =>
        ((first is not null) && (second is not null) && ReferenceEquals(objA: first.m_content, objB: second.m_content));

    // Instances contain mesh references and three transforms. Keep the rows in shared-pool
    // pages below the LOH threshold. The content claim owns every page, including a partial
    // last one. Indexing and iteration use the same stable draw order as the device prefix.
    private sealed class InstanceRows(IAllocationObserver owner) {
        private static readonly int PageShift = BitOperations.Log2((uint)(RentedArrays.MaxPooledBytes / Unsafe.SizeOf<Instance>()));
        private static readonly int PageSize = 1 << PageShift;
        private Instance[][] m_pages = [];
        private int m_capacity;

        public int Length { get; private set; }
        public long Bytes { get; private set; }
        public ref readonly Instance this[int index] => ref m_pages[index >> PageShift][index & (PageSize - 1)];

        public void Reserve(int count) {
            m_capacity = count;
            m_pages = new Instance[count.CeilingDivide(divisor: PageSize)][];
        }
        public void Add(in Instance instance) {
            var page = Length >> PageShift;
            var at = Length & (PageSize - 1);
            if (at == 0) {
                m_pages[page] = RentedArrays.Rent<Instance>(minimumLength: Math.Min(PageSize, m_capacity - Length), owner: owner);
                Bytes += (long)m_pages[page].Length * Unsafe.SizeOf<Instance>();
            }
            m_pages[page][at] = instance;
            Length++;
        }
        public void Release() {
            foreach (var page in m_pages) {
                if (page is not null) { RentedArrays.Return(array: page, owner: owner); }
            }
            m_pages = [];
            Length = 0;
            Bytes = 0;
        }
        public Enumerator GetEnumerator() => new(this);
        public struct Enumerator(InstanceRows rows) {
            private int m_index = -1;
            public readonly ref readonly Instance Current => ref rows[m_index];
            public bool MoveNext() => ++m_index < rows.Length;
        }
    }

    private static MemoryAccount.Owner CreateWorkspace(MemoryAccount account) => account.CreateOwner(
        name: "sdf.mesh-gi.scene-build", memoryClass: MemoryClass.Workspace, allowance: MemoryAllowance.Authoring);

    // Each parallel geometry needs two bounds and an ordinal for each piece while
    // flattening, then centroids, order and at most two tree nodes per piece. The
    // initial estimate uses the selected levels. A refill knows its actual split count.
    private static long WorkspaceBytes(long count, int rowBytes) =>
        checked(count * (3L * Unsafe.SizeOf<Vector3>() + sizeof(int) + 2L * Unsafe.SizeOf<Node>() + rowBytes));

    // Every scene sharing this content holds a claim on its draw pages and top-level
    // placement data. Only the final release returns pages to the pool.
    private sealed class Content : TraceRows {
        private ClaimCount m_claims = new(claims: 1);

        public readonly MemoryAccount.Owner Memory;
        // The entries' and nodes' native storage, charged to Memory and freed at the last release.
        public readonly RentedScope Native;
        public readonly InstanceRows Instances;
        public int InstanceCount => Instances.Length;
        public OwnedBuffer<Entry>? EntryStorage;
        public int EntryCount;
        public OwnedBuffer<Node>? NodeStorage;
        public int NodeCount;

        public Node Root;
        public long HierarchyBytes => Present ? NodeCount * (long)Unsafe.SizeOf<Node>() + EntryCount * (long)Unsafe.SizeOf<Entry>() : 0;
        protected override void Free() {
            EntryStorage?.Free();
            NodeStorage?.Free();
        }
        protected override bool Rebuild() {
            using var workspace = CreateWorkspace(Memory.Account);
            _ = BuildTop(this, workspace, default);
            return true;
        }

        public Content(MemoryAccount account) {
            Memory = account.CreateOwner(name: "sdf.mesh-gi.trace-scene", memoryClass: MemoryClass.Elastic);
            Native = new RentedScope(owner: Memory);
            Instances = new InstanceRows(Memory);
        }

        public ReadOnlySpan<Entry> Entries => ((EntryStorage is { } storage) ? storage.GetSpan() : default);
        public ReadOnlySpan<Node> Nodes => ((NodeStorage is { } storage) ? storage.GetSpan() : default);

        public Content Acquire() {
            m_claims.Acquire(owner: this);
            return this;
        }
        public void Release() {
            if (!m_claims.Release()) { return; }

            Close();
            Instances.Release();
            (EntryStorage, NodeStorage) = (null, null);
            (EntryCount, NodeCount) = (0, 0);
            Native.Dispose();
            ReleaseStorage(Memory);
        }
    }

    private SdfMeshIrradianceScene(SdfMeshIrradianceScene source) {
        m_content = source.m_content.Acquire();
        m_geometries = source.m_geometries;
        m_retained = [];
        TriangleCount = source.TriangleCount;
        GeometriesBuilt = source.GeometriesBuilt;
        TrianglesBuilt = source.TrianglesBuilt;
        Materials = source.Materials;
        Emitters = source.Emitters;
        EmitterDigest = source.EmitterDigest;
        Counters = source.Counters;
        TopDepth = source.TopDepth;
        GeometryDepth = source.GeometryDepth;
        MedianSplits = source.MedianSplits;
        m_meshClaims = source.m_meshClaims.Clone();
        AcquireGeometries();
    }

    /// <summary>The most triangles of geometry no draw of a scene uses that the scene keeps for a later scene built from
    /// it, the most recently drawn first: a responding placement toggled back takes its earlier geometry again.</summary>
    public const long RetainedTriangles = 8_000_000L;

    // Fill the packed leaf count before adding another pair of bounding boxes. Triangle tests still read the
    // original mesh vertices; denser leaves change storage and traversal work, not the nearest surface.
    private const int LeafTriangles = Node.MaxCount;
    private const int Bins = 12;
    // A node range at least this many primitives wide builds its two children in parallel, and a geometry at least
    // this many triangles wide prepares its triangles in parallel chunks of it.
    private const int ParallelPrimitives = 16_384;
    private const int StackDepth = SdfMeshProbeTrace.StackDepth;
    // The widest subtree of a geometry the top level indexes on its own (Geometry.Braids).
    private const int BraidTriangles = 1024;

    private readonly Dictionary<GeometryKey, Geometry> m_geometries;
    private readonly List<KeyValuePair<GeometryKey, Geometry>> m_retained;

    /// <summary>Gets the triangles the scene's draws hold, a geometry drawn twice counted twice.</summary>
    public long TriangleCount { get; }
    /// <summary>Gets the static draws the scene holds.</summary>
    public int DrawCount => m_content.InstanceCount;
    /// <summary>Gets the scene's top-level entries: one a braid of a static draw.</summary>
    public int EntryCount => m_content.EntryCount;
    /// <summary>Gets the distinct geometries the scene's draws hold.</summary>
    public int GeometryCount => m_geometries.Count;
    /// <summary>Gets the geometries the build of the scene built: those no previous scene held.</summary>
    public int GeometriesBuilt { get; }
    /// <summary>Gets the triangles of the geometries the build of the scene built.</summary>
    public long TrianglesBuilt { get; }
    /// <summary>Gets the geometries the scene took from the scene it was built from.</summary>
    public int GeometriesReused => (GeometryCount - GeometriesBuilt);
    /// <summary>Gets the triangles of the geometry the scene keeps for a later scene though no draw of its own uses it.</summary>
    public long TrianglesRetained { get; }
    /// <summary>Deepest top-level leaf, with the root at depth zero.</summary>
    public int TopDepth { get; }
    /// <summary>Deepest geometry leaf, with each geometry's root at depth zero.</summary>
    public int GeometryDepth { get; }
    /// <summary>Splits forced to the median to keep the hierarchy within the shared traversal stack.</summary>
    public int MedianSplits { get; }
    /// <summary>Traversal assertion counters, shared with the owning volume when built for presentation.</summary>
    public WorkCounterSet Counters { get; private init; } = null!;

    /// <summary>Gets the currently allocated node, entry and triangle-ordinal bytes, including retained geometries.</summary>
    public long HierarchyBytes => m_content.HierarchyBytes + m_geometries.Values.Sum(static geometry => geometry.HierarchyBytes) +
        m_retained.Sum(static entry => entry.Value.HierarchyBytes);

    /// <summary>Gets the resident descriptors for placements and for rebuilding the hierarchy.</summary>
    public long DescriptorBytes => m_content.Instances.Bytes + Materials.LongLength * sizeof(int) +
        m_geometries.Values.Sum(static geometry => geometry.DescriptorBytes) + m_retained.Sum(static entry => entry.Value.DescriptorBytes);

    internal struct Node {
        private const int CountBits = SdfMeshProbeTrace.NodeCountBits;

        public Vector3 Low;
        public Vector3 High;

        private int m_firstAndCount;

        // A leaf's first primitive, or an inner node's first child (its second follows it).
        public readonly int First => (m_firstAndCount >> CountBits);
        // A leaf's primitive count; zero for an inner node.
        public readonly int Count => m_firstAndCount & ((1 << CountBits) - 1);
        // The first index and count as one word, as a packed node keeps them.
        public readonly int LinkWord => m_firstAndCount;

        // The most primitives a leaf can hold.
        public const int MaxCount = ((1 << CountBits) - 1);

        public void Link(int first, int count) => m_firstAndCount = (first << CountBits) | count;
    }
    // 16 bytes: a geometry node's bounds as steps of its braid's frame (BraidFrame), then the link Node holds. The GPU
    // record is the same words (SdfMeshProbeTrace.PackedNodeWords), decoded by sdfProbePackedSlab.
    internal struct PackedNode {
        private ushort m_lowX, m_lowY, m_lowZ, m_highX, m_highY, m_highZ;
        private int m_firstAndCount;

        public readonly int First => (m_firstAndCount >> SdfMeshProbeTrace.NodeCountBits);
        public readonly int Count => m_firstAndCount & Node.MaxCount;

        public static PackedNode Of(in Node node, in BraidFrame frame) => new() {
            m_lowX = BraidFrame.Below(value: node.Low.X, low: frame.Low.X, step: frame.Step.X),
            m_lowY = BraidFrame.Below(value: node.Low.Y, low: frame.Low.Y, step: frame.Step.Y),
            m_lowZ = BraidFrame.Below(value: node.Low.Z, low: frame.Low.Z, step: frame.Step.Z),
            m_highX = BraidFrame.Above(value: node.High.X, low: frame.Low.X, step: frame.Step.X),
            m_highY = BraidFrame.Above(value: node.High.Y, low: frame.Low.Y, step: frame.Step.Y),
            m_highZ = BraidFrame.Above(value: node.High.Z, low: frame.Low.Z, step: frame.Step.Z),
            m_firstAndCount = node.LinkWord,
        };

        // The record's first three words, each two steps with the first in the low half.
        public readonly uint Word(int index) => index switch {
            0 => (m_lowX | ((uint)m_lowY << 16)),
            1 => (m_lowZ | ((uint)m_highX << 16)),
            _ => (m_highY | ((uint)m_highZ << 16)),
        };
        public readonly Vector3 LowIn(in BraidFrame frame) => frame.Decode(steps: new Vector3(x: m_lowX, y: m_lowY, z: m_lowZ));
        public readonly Vector3 HighIn(in BraidFrame frame) => frame.Decode(steps: new Vector3(x: m_highX, y: m_highY, z: m_highZ));
    }
    // A braid subtree's frame: its root's low corner and a step per axis such that PackedSteps steps reach at least its
    // root's high corner. A bound decodes to low + steps * step, the same float expression on the GPU (sdfProbePackedSlab,
    // marked precise), so both walks read one box.
    //
    // Invariant: a decoded low is at most the node's true low and a decoded high at least its true high, so a packed
    // node never admits less than the float node it packs; Below and Above, the only encoders, check each step against
    // that same decode.
    internal readonly record struct BraidFrame(Vector3 Low, Vector3 Step) {
        public static BraidFrame Over(Vector3 low, Vector3 high) {
            var step = Vector3.Max(value1: ((high - low) / SdfMeshProbeTrace.PackedSteps), value2: Vector3.Zero);

            return new(Low: low, Step: new Vector3(x: Reaching(high: high.X, low: low.X, step: step.X), y: Reaching(high: high.Y, low: low.Y, step: step.Y), z: Reaching(high: high.Z, low: low.Z, step: step.Z)));
        }
        public Vector3 Decode(Vector3 steps) => (Low + (steps * Step));
        public Vector3 High => Decode(steps: new Vector3(value: SdfMeshProbeTrace.PackedSteps));

        // One axis's step, raised until the last step reaches the high bound in the decode's own float arithmetic.
        private static float Reaching(float low, float high, float step) {
            while ((low + (SdfMeshProbeTrace.PackedSteps * step)) < high) { step = MathF.BitIncrement(x: step); }
            return step;
        }
        // The largest step count whose decode lies at or below the value.
        public static ushort Below(float value, float low, float step) {
            if (!(step > 0f)) { return 0; }
            var steps = Math.Clamp(value: (int)MathF.Floor(x: ((value - low) / step)), min: 0, max: SdfMeshProbeTrace.PackedSteps);

            while ((steps > 0) && ((low + (steps * step)) > value)) { steps--; }
            return (ushort)steps;
        }
        // The smallest step count whose decode lies at or above the value.
        public static ushort Above(float value, float low, float step) {
            if (!(step > 0f)) { return 0; }
            var steps = Math.Clamp(value: (int)MathF.Ceiling(x: ((value - low) / step)), min: 0, max: SdfMeshProbeTrace.PackedSteps);

            while ((steps < SdfMeshProbeTrace.PackedSteps) && ((low + (steps * step)) < value)) { steps++; }
            return (ushort)steps;
        }
    }

    /// <summary>Builds the scene of a frame's static mesh draws: every draw that is not dynamic.</summary>
    /// <param name="draws">The frame's mesh draws.</param>
    /// <param name="previous">The scene the draws change, whose geometries the new scene takes rather than builds, or
    /// <see langword="null"/> to build every geometry.</param>
    /// <param name="counters">The owning volume's traversal counters, or null for a scene-local counter set.</param>
    /// <returns>The scene, empty when no static draw holds a triangle. An empty scene has no occluders and can still
    /// supply measured sky irradiance; it is distinct from a scene not built yet.</returns>
    /// <param name="traceError">The most a traced surface may stand from a mesh's own triangles, in the mesh's object
    /// units: each mesh traces its coarsest level whose measured error is within it (<see cref="SdfMeshLevel.Error"/>),
    /// or its own triangles. Zero, the default, traces every mesh's own triangles.</param>
    /// <param name="allocator">The native allocator for geometry descriptors and traversal tables, or
    /// <see langword="null"/> for the process allocator. The scene borrows mesh planes under a hold.</param>
    /// <param name="emits">The test of whether a program material emits light the volume samples as an emitter
    /// (<see cref="Emitters"/>), or <see langword="null"/> to gather none.</param>
    /// <param name="jobs">The pool the build's independent parts fork across (its geometries, their triangles' pieces and
    /// the halves of a large hierarchy), or <see langword="null"/> to build every part in order on the calling thread.</param>
    /// <param name="jobClass">The class those forks run at: <see cref="JobClass.Lighting"/> for a volume's background
    /// build, <see cref="JobClass.Frame"/> for a lighting-converged frame's own. A build that runs inside background work
    /// forks at that work's class whatever is named.</param>
    /// <param name="account">Pays for new geometry, placement tables and workspace. Defaults to the previous
    /// scene's account or the process account for a first build. Shared geometry keeps its original owner.</param>
    /// <exception cref="ArgumentNullException"><paramref name="draws"/> is <see langword="null"/>.</exception>
    public static SdfMeshIrradianceScene Build(IReadOnlyList<SdfMeshDraw> draws, SdfMeshIrradianceScene? previous = null, WorkCounterSet? counters = null, float traceError = 0f, IAllocator? allocator = null, Func<int, bool>? emits = null, JobPool? jobs = null, JobClass jobClass = JobClass.Lighting, MemoryAccount? account = null) {
        ArgumentNullException.ThrowIfNull(argument: draws);

        var fork = new ForkTarget(Class: jobClass, Pool: jobs);

        var geometries = new Dictionary<GeometryKey, Geometry>();
        var pending = new List<(GeometryKey Key, SdfMesh Mesh)>();
        List<Geometry>? borrowed = null;
        var statics = 0;
        var triangles = 0L;

        // Indexed: an interface list's enumerator is an allocation.
        for (var index = 0; (index < draws.Count); index++) {
            var draw = draws[index];

            if (!draw.IsStatic) { continue; }

            statics++;

            var key = GeometryKey.Of(error: traceError, mesh: draw.Mesh);

            if (geometries.ContainsKey(key: key)) { continue; }
            if ((previous is not null) && previous.TryFind(geometry: out var held, key: key)) {
                geometries.Add(key: key, value: held);
                continue;
            }
            // Another scene of the same mesh (a second residency of the world, whose draws the mesh region store
            // hands the same meshes) built its geometry already: the build takes a claim on it, which it gives back
            // once the scene holds its own.
            if (Geometry.TryAcquireShared(key: key, geometry: out var shared)) {
                geometries.Add(key: key, value: shared);
                (borrowed ??= []).Add(item: shared);
                continue;
            }
            geometries.Add(key: key, value: null!);
            pending.Add(item: (key, draw.Mesh));
            triangles += key.Level == 0 ? draw.Mesh.TriangleCount : draw.Mesh.Levels[key.Level - 1].TriangleCount;
        }

        var built = new Geometry?[pending.Count];

        account ??= previous?.m_content.Memory.Account ?? MemoryAccount.Shared;
        var workspace = CreateWorkspace(account);
        var content = new Content(account);
        try {
            var peak = WorkspaceBytes(triangles, sizeof(int));
            if (peak > 0 && !workspace.TryReserveWorkspace(peak, SdfGpuWork.WorkspaceWindow)) {
                throw new HostMemoryRefusedException(workspace.Name, peak);
            }

            // The largest first, so one long build does not start last.
            pending.Sort(comparison: static (a, b) => b.Mesh.TriangleCount.CompareTo(value: a.Mesh.TriangleCount));
            fork.Run(partitions: pending.Count, body: index => built[index] = Geometry.Build(key: pending[index].Key, mesh: pending[index].Mesh, workspace: workspace, allocator: allocator, fork: fork));

            var trianglesBuilt = 0L;
            var geometriesBuilt = 0;

            for (var index = 0; (index < pending.Count); index++) {
                // A mesh that read as nothing has no geometry: its key leaves the scene and its draws with it.
                if (built[index] is not { } geometry) {
                    _ = geometries.Remove(key: pending[index].Key);
                    continue;
                }
                geometries[pending[index].Key] = geometry;
                geometriesBuilt++;
                trianglesBuilt += geometry.Count;
                Geometry.Share(key: pending[index].Key, geometry: geometry);
            }

            content.Instances.Reserve(statics);

            var materials = new HashSet<int>();
            var reused = 0;
            for (var index = 0; (index < draws.Count); index++) {
                var draw = draws[index];

                if (!draw.IsStatic) { continue; }

                // A draw whose mesh read as nothing when its geometry was built has none, and is left out.
                if (!geometries.TryGetValue(key: GeometryKey.Of(error: traceError, mesh: draw.Mesh), value: out var geometry)) { continue; }

                // Stable rows retain the transform inverse, normal matrix and error bound.
                // Recheck geometry and placement even at an unchanged ordinal. A cut, duplicate
                // or omitted mesh may have changed the order of the compact instance array.
                Instance instance;
                if (previous is not null && index < previous.DrawCount &&
                    previous.m_content.Instances[index].TryReuse(in draw, geometry, out instance)) {
                    reused++;
                } else if (!Instance.TryCreate(in draw, geometry, out instance)) {
                    continue;
                }
                content.Instances.Add(in instance);
                foreach (var offset in draw.Mesh.MaterialOffsets(geometry.Level)) {
                    materials.Add(draw.Material + (int)offset);
                }
            }
            counters?.Add(SdfMeshIrradiance.ReusedPlacements, reused);
            var order = content.Memory.AllocateArray<int>(materials.Count);
            materials.CopyTo(order);

            Array.Sort(array: order);
            var (emitters, emitterDigest) = ((emits is null) ? (Array.Empty<SdfMeshEmitter>(), 0UL) : GatherEmitters(emits: emits, instances: content.Instances));

            return new SdfMeshIrradianceScene(
                content: content, workspace: workspace,
                geometries: geometries,
                draws: draws,
                fork: fork,
                geometriesBuilt: geometriesBuilt,
                retained: Retain(geometries: geometries, previous: previous),
                trianglesBuilt: trianglesBuilt
            ) { Materials = order, Emitters = emitters, EmitterDigest = emitterDigest, Counters = counters ?? new(SdfMeshIrradiance.SourceName, SdfMeshIrradiance.Kinds) };
        } catch {
            content.Release();
            throw;
        } finally {
            foreach (var geometry in built) { geometry?.Release(); }
            if (borrowed is not null) {
                foreach (var geometry in borrowed) { geometry.Release(); }
            }
            ReleaseStorage(workspace);
        }
    }

    /// <summary>Gets the program material ids the scene's triangles carry, in increasing order: the materials a ray that
    /// meets the scene reads, and the only ones whose values its bounce light depends on.</summary>
    public int[] Materials { get; private init; } = [];

    // Takes the content, whose draws Build filled, and fills its entries and nodes; Build releases it if this throws.
    private static (int Depth, int Medians, long Triangles) BuildTop(Content content, MemoryAccount.Owner workspace, ForkTarget fork) {
        var instances = content.Instances;
        var count = 0;
        var triangles = 0L;
        var depth = 0;
        var medians = 0;

        foreach (ref readonly var instance in instances) { count += instance.Geometry.Braids.Length; }
        var peak = WorkspaceBytes(count, Unsafe.SizeOf<Entry>());
        if (peak > 0 && !workspace.TryReserveWorkspace(peak, SdfGpuWork.WorkspaceWindow)) {
            throw new HostMemoryRefusedException(workspace.Name, peak);
        }

        // Build workspace only, native: the scene keeps none of these past its build.
        using (var entries = OwnedBuffer<Entry>.OfLength(allocator: null, clear: false, length: count, observer: workspace))
        using (var lows = OwnedBuffer<Vector3>.OfLength(allocator: null, clear: false, length: count, observer: workspace))
        using (var highs = OwnedBuffer<Vector3>.OfLength(allocator: null, clear: false, length: count, observer: workspace)) {
            var entryAt = entries.GetSpan();
            var lowAt = lows.GetSpan();
            var highAt = highs.GetSpan();
            var at = 0;

            // The top level indexes each draw's braid subtrees, not its root, so overlapping draws separate as one
            // hierarchy over all their triangles would.
            for (var index = 0; (index < instances.Length); index++) {
                ref readonly var instance = ref instances[index];

                triangles += instance.Geometry.Count;
                var braids = instance.Geometry.Braids;
                var frames = instance.Geometry.Frames;

                for (var braid = 0; (braid < braids.Length); braid++) {
                    ref readonly var frame = ref frames[braid];
                    var (low, high) = (frame.Low, frame.High);

                    (lowAt[at], highAt[at]) = (instance.Identity ? (low, high) : Bounds(high: high, low: low, matrix: instance.ObjectToWorld));
                    entryAt[at++] = new Entry(Instance: index, Node: braids[braid], Braid: braid);
                }
            }
            content.NodeStorage ??= content.Native.RentList<Node>();
            content.EntryStorage ??= content.Native.RentList<Entry>();
            content.EntryStorage.Resize(length: count, clear: false, preserve: false);
            if (count > 0) {
                var (nodeCount, order, topDepth, topMedians) = Hierarchy.Build(braid: 0, count: count, highs: highs, leaf: 1, lows: lows, name: "mesh GI static scene", nodes: content.NodeStorage, workspace: workspace, fork: fork);

                using (order) {
                    var ordered = order.GetSpan();
                    var into = content.EntryStorage.GetSpan();

                    for (var index = 0; (index < count); index++) { into[index] = entryAt[ordered[index]]; }
                }
                (content.NodeCount, depth, medians) = (nodeCount, topDepth, topMedians);
            }
            content.EntryCount = count;
        }

        return (depth, medians, triangles);
    }

    private SdfMeshIrradianceScene(Content content, MemoryAccount.Owner workspace, Dictionary<GeometryKey, Geometry> geometries, IReadOnlyList<SdfMeshDraw> draws, List<KeyValuePair<GeometryKey, Geometry>> retained, int geometriesBuilt, long trianglesBuilt, ForkTarget fork) {
        var (depth, medians, triangles) = BuildTop(content, workspace, fork);
        if (content.NodeCount != 0) { content.Root = content.Nodes[0]; }
        m_content = content;
        TopDepth = depth;
        GeometryDepth = geometries.Values.Select(static geometry => geometry.Depth).DefaultIfEmpty().Max();
        MedianSplits = medians + geometries.Values.Sum(static geometry => geometry.MedianSplits);
        m_geometries = geometries;
        m_retained = retained;
        GeometriesBuilt = geometriesBuilt;
        TriangleCount = triangles;
        TrianglesBuilt = trianglesBuilt;
        TrianglesRetained = retained.Sum(selector: static entry => ((long)entry.Value.Count));
        // The draws' meshes; each geometry, retained ones included, pins the mesh it reads itself (Geometry.Mesh).
        m_meshClaims = new SdfMeshClaims(meshes: draws.Where(predicate: static draw => draw.IsStatic).Select(selector: static draw => draw.Mesh));
        AcquireGeometries();
    }

    private void AcquireGeometries() {
        foreach (var geometry in m_geometries.Values) { geometry.Acquire(); }
        foreach (var entry in m_retained) { entry.Value.Acquire(); }
    }
    // All workers have joined or the last reader has released its claim. This also accounts for
    // partially constructed arrays abandoned when a parallel build was refused.
    private static void ReleaseStorage(MemoryAccount.Owner owner) {
        owner.Change(-owner.Bytes, MemoryBacking.Managed);
        owner.Dispose();
    }

    private bool TryFind(GeometryKey key, out Geometry geometry) {
        if (m_geometries.TryGetValue(key: key, value: out geometry!)) { return true; }
        foreach (var entry in m_retained) {
            if (entry.Key == key) {
                geometry = entry.Value;
                return true;
            }
        }

        return false;
    }
    // The geometries a new scene keeps though none of its draws uses them: the previous scene's own, then those it kept,
    // up to RetainedTriangles.
    private static List<KeyValuePair<GeometryKey, Geometry>> Retain(Dictionary<GeometryKey, Geometry> geometries, SdfMeshIrradianceScene? previous) {
        var retained = new List<KeyValuePair<GeometryKey, Geometry>>();

        if (previous is null) { return retained; }

        var budget = RetainedTriangles;

        foreach (var entry in previous.m_geometries.Concat(second: previous.m_retained)) {
            if (geometries.ContainsKey(key: entry.Key) || (entry.Value.Count > budget)) { continue; }
            retained.Add(item: entry);
            budget -= entry.Value.Count;
        }

        return retained;
    }

    /// <summary>Finds the nearest triangle a ray meets within a distance.</summary>
    /// <param name="origin">The ray's origin, in world space.</param>
    /// <param name="direction">The ray's unit direction.</param>
    /// <param name="maximum">The farthest distance to search, in metres.</param>
    /// <param name="distance">The hit's distance along the ray.</param>
    /// <param name="normal">The hit triangle's geometric unit normal in world space, wound as its mesh winds it.</param>
    /// <param name="material">The hit triangle's program material.</param>
    /// <returns><see langword="true"/> when the ray meets a triangle.</returns>
    public bool Intersect(Vector3 origin, Vector3 direction, float maximum, out float distance, out Vector3 normal, out int material) =>
        Intersect(bakeHalfDiagonal: out _, direction: direction, distance: out distance, material: out material, maximum: maximum, normal: out normal, origin: origin);
    /// <summary>Finds the nearest retained triangle and the uncertainty of its own contour lattice.</summary>
    /// <param name="origin">World-space ray origin.</param>
    /// <param name="direction">Unit ray direction.</param>
    /// <param name="maximum">Search distance in metres.</param>
    /// <param name="distance">Hit distance in metres.</param>
    /// <param name="normal">Geometric surface normal.</param>
    /// <param name="material">Program material.</param>
    /// <param name="bakeHalfDiagonal">Half of the hit draw's world-space contour cell diagonal; zero for authored triangles.</param>
    /// <returns>Whether a retained triangle was hit.</returns>
    public bool Intersect(Vector3 origin, Vector3 direction, float maximum, out float distance, out Vector3 normal, out int material, out float bakeHalfDiagonal) =>
        Intersect(origin, direction, maximum, out distance, out normal, out material, out bakeHalfDiagonal, out _, out _);

    /// <summary>Finds the nearest hit, also returning its scene instance and original mesh triangle ordinal, or -1 for a miss.</summary>
    public bool Intersect(Vector3 origin, Vector3 direction, float maximum, out float distance, out Vector3 normal, out int material, out float bakeHalfDiagonal, out int instance, out int triangle) {
        var content = m_content;
        using var top = content.Read();
        var inverse = Reciprocal(direction: direction);
        var nearest = new DrawLeaves(any: false, direction: direction, entries: content.Entries, instances: content.Instances, inverse: inverse, origin: origin, counters: Counters, toward: false);

        distance = maximum;
        bakeHalfDiagonal = 0;
        if (top.Available && (content.NodeCount > 0) && Slab(low: content.Nodes[0].Low, high: content.Nodes[0].High, origin: origin, inverse: inverse, maximum: distance, entry: out _)) {
            Walk(distance: ref distance, inverse: inverse, leaves: ref nearest, nodes: new FloatNodes(nodes: content.Nodes), origin: origin, start: 0, counters: Counters);
        }
        instance = nearest.Instance;
        triangle = nearest.Triangle;
        if (nearest.Instance < 0) {
            normal = default;
            material = 0;
            return false;
        }

        ref readonly var hit = ref content.Instances[nearest.Instance];

        normal = hit.NormalOf(triangle: nearest.Triangle);
        material = hit.MaterialOf(triangle: nearest.Triangle);
        bakeHalfDiagonal = hit.BakeHalfDiagonal;
        return true;
    }
    // A bounce samples the volume at a front hit on this tree. A box disjoint from every leaf contains no
    // such receiver, including on later bounces. Leaf bounds may conservatively cover empty air.
    internal bool MayContainReceiver(Vector3 low, Vector3 high) {
        if (m_content.NodeCount == 0) { return false; }
        // This is a conservative rejection test in every lighting pass, including GPU-only
        // passes. Use the scene bounds after upload so a lighting tick cannot recreate and
        // indefinitely retain the top-level hierarchy just to skip empty space.
        ref readonly var root = ref m_content.Root;
        if (!SdfBoundAlgebra.BoxesMeet(root.Low, root.High, low, high)) { return false; }
        using var top = m_content.ReadResident();
        return !top.Available || MayContainReceiver(0, low, high);
    }

    private bool MayContainReceiver(int index, Vector3 low, Vector3 high) {
        ref readonly var node = ref m_content.Nodes[index];
        return SdfBoundAlgebra.BoxesMeet(node.Low, node.High, low, high) &&
            (node.Count != 0 || MayContainReceiver(node.First, low, high) || MayContainReceiver(node.First + 1, low, high));
    }
    // A ray already outside a face of the scene and pointing away from that face cannot hit a caster.
    internal bool PointsOutside(Vector3 origin, Vector3 direction) {
        if (m_content.NodeCount == 0) { return true; }
        ref readonly var root = ref m_content.Root;
        for (var axis = 0; axis < 3; axis++) {
            if ((origin[axis] < root.Low[axis] && direction[axis] <= 0f) ||
                (origin[axis] > root.High[axis] && direction[axis] >= 0f)) { return true; }
        }
        return false;
    }

    /// <summary>Returns whether a ray reaches a distance without meeting a triangle.</summary>
    /// <param name="origin">The ray's origin, in world space.</param>
    /// <param name="direction">The ray's unit direction.</param>
    /// <param name="maximum">The distance it must reach, in metres.</param>
    /// <returns><see langword="true"/> when nothing blocks the ray.</returns>
    public bool Unblocked(Vector3 origin, Vector3 direction, float maximum) => Unblocked(direction: direction, maximum: maximum, origin: origin, toward: false);
    /// <summary>Returns whether a ray from a point reaches a point light: what blocks it is an open sheet it meets or a
    /// solid it leaves, a face of an enclosed solid that faces the light (<see cref="SdfMeshProbeTrace.SolidWord"/>). A
    /// solid that holds the light, its fixture, is entered and never left short of it, so it never hides the light,
    /// however deep in it the light sits; a solid between the point and the light is left on its far side and blocks it.
    /// The answer depends on the geometry and the light's position alone, never on its power.</summary>
    /// <param name="origin">The ray's origin, in world space, outside every solid.</param>
    /// <param name="direction">The ray's unit direction, toward the light.</param>
    /// <param name="maximum">The distance it must reach, in metres: the light's.</param>
    /// <returns><see langword="true"/> when nothing blocks the ray.</returns>
    public bool ReachesLight(Vector3 origin, Vector3 direction, float maximum) => Unblocked(direction: direction, maximum: maximum, origin: origin, toward: true);
    private bool Unblocked(Vector3 origin, Vector3 direction, float maximum, bool toward) {
        var content = m_content;
        using var top = content.Read();
        var inverse = Reciprocal(direction: direction);
        var any = new DrawLeaves(any: true, direction: direction, entries: content.Entries, instances: content.Instances, inverse: inverse, origin: origin, counters: Counters, toward: toward);
        var distance = maximum;

        if (top.Available && (content.NodeCount > 0) && Slab(low: content.Nodes[0].Low, high: content.Nodes[0].High, origin: origin, inverse: inverse, maximum: distance, entry: out _)) {
            Walk(distance: ref distance, inverse: inverse, leaves: ref any, nodes: new FloatNodes(nodes: content.Nodes), origin: origin, start: 0, counters: Counters);
        }
        return (any.Instance < 0);
    }

    // The nodes under start a ray's slab test admits, nearer child first, each leaf handed to the leaves; a leaf that
    // answers true ends the walk. A hit shortens distance, which prunes the nodes behind it. The caller has admitted
    // start: the top level's root by its own test, a braid subtree by the top-level leaf that names it.
    [SkipLocalsInit]
    private static void Walk<TNodes, TLeaves>(TNodes nodes, int start, Vector3 origin, Vector3 inverse, ref float distance, ref TLeaves leaves, WorkCounterSet counters) where TNodes : INodes, allows ref struct where TLeaves : ILeaves, allows ref struct {
        Span<int> stack = stackalloc int[StackDepth];
        var top = 0;

        stack[top++] = start;

        while (top > 0) {
            var node = stack[--top];
            var count = nodes.Count(node: node);

            if (count > 0) {
                if (leaves.Visit(first: nodes.First(node: node), count: count, distance: ref distance)) { return; }
                continue;
            }

            var left = nodes.First(node: node);
            var right = (left + 1);
            nodes.Box(high: out var leftHigh, low: out var leftLow, node: left);
            nodes.Box(high: out var rightHigh, low: out var rightLow, node: right);
            var hitLeft = Slab(low: leftLow, high: leftHigh, origin: origin, inverse: inverse, maximum: distance, entry: out var leftEntry);
            var hitRight = Slab(low: rightLow, high: rightHigh, origin: origin, inverse: inverse, maximum: distance, entry: out var rightEntry);

            if (top + (hitLeft ? 1 : 0) + (hitRight ? 1 : 0) > stack.Length) {
                counters.Count(SdfMeshIrradiance.TraversalFaults);
                throw new InvalidOperationException("mesh GI traversal exceeded its builder-certified stack depth.");
            }

            if (hitLeft && hitRight) {
                // The nearer child is visited first: it pops after the farther one is pushed.
                if (leftEntry <= rightEntry) {
                    stack[top++] = right;
                    stack[top++] = left;
                } else {
                    stack[top++] = left;
                    stack[top++] = right;
                }
            } else if (hitLeft) {
                stack[top++] = left;
            } else if (hitRight) {
                stack[top++] = right;
            }
        }
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 Reciprocal(Vector3 direction) => (Vector3.One / direction);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Slab(Vector3 low, Vector3 high, Vector3 origin, Vector3 inverse, float maximum, out float entry) {
        var t0 = ((low - origin) * inverse);
        var t1 = ((high - origin) * inverse);
        var near = Vector3.Min(value1: t0, value2: t1);
        var far = Vector3.Max(value1: t0, value2: t1);

        entry = MathF.Max(x: MathF.Max(x: near.X, y: near.Y), y: MathF.Max(x: near.Z, y: 0f));

        var exit = MathF.Min(x: MathF.Min(x: far.X, y: far.Y), y: MathF.Min(x: far.Z, y: maximum));

        return (entry <= exit);
    }

    // What a walk does at a leaf: the top level enters each draw's geometry, a geometry tests its triangles.
    private interface ILeaves {
        bool Visit(int first, int count, ref float distance);
    }
    // The nodes a walk reads: the top level's float nodes, or one braid of a geometry's packed nodes in its frame.
    private interface INodes {
        int Count(int node);
        int First(int node);
        void Box(int node, out Vector3 low, out Vector3 high);
    }
    private readonly ref struct FloatNodes(ReadOnlySpan<Node> nodes) : INodes {
        private readonly ReadOnlySpan<Node> m_nodes = nodes;

        public int Count(int node) => m_nodes[node].Count;
        public int First(int node) => m_nodes[node].First;
        public void Box(int node, out Vector3 low, out Vector3 high) {
            ref readonly var at = ref m_nodes[node];

            (low, high) = (at.Low, at.High);
        }
    }
    private readonly ref struct PackedNodes(ReadOnlySpan<PackedNode> nodes, BraidFrame frame) : INodes {
        private readonly ReadOnlySpan<PackedNode> m_nodes = nodes;
        private readonly BraidFrame m_frame = frame;

        public int Count(int node) => m_nodes[node].Count;
        public int First(int node) => m_nodes[node].First;
        public void Box(int node, out Vector3 low, out Vector3 high) {
            ref readonly var at = ref m_nodes[node];

            (low, high) = (at.LowIn(frame: in m_frame), at.HighIn(frame: in m_frame));
        }
    }
    // The top level's leaves: a braid subtree of a draw's geometry each, walked by the ray in the geometry's frame. A ray
    // carried through an affine transform keeps its parameter, so distances compare across draws.
    // `toward`: the ray goes toward a point light, and a solid instance blocks it only where it leaves the solid.
    private ref struct DrawLeaves(ReadOnlySpan<Entry> entries, InstanceRows instances, Vector3 origin, Vector3 direction, Vector3 inverse, bool any, WorkCounterSet counters, bool toward) : ILeaves {
        private readonly ReadOnlySpan<Entry> m_entries = entries;
        public int Instance = -1;
        public int Triangle = -1;

        public bool Visit(int first, int count, ref float distance) {
            for (var index = first; (index < (first + count)); index++) {
                var entry = m_entries[index];
                ref readonly var instance = ref instances[entry.Instance];
                var local = (instance.Identity ? direction : Vector3.TransformNormal(normal: direction, matrix: instance.WorldToObject));
                using var held = instance.Geometry.Mesh.Hold();
                if (!held.Readable) { continue; }
                using var rows = instance.Geometry.Read();
                if (!rows.Available) { continue; }
                var triangles = new TriangleLeaves(any: any, direction: local, geometry: instance.Geometry, positions: held.Positions, indices: held.LevelIndices(instance.Geometry.Level),
                    origin: (instance.Identity ? origin : Vector3.Transform(position: origin, matrix: instance.WorldToObject)), leaving: (toward && instance.Solid));

                Walk(distance: ref distance, inverse: (instance.Identity ? inverse : Reciprocal(direction: local)), leaves: ref triangles, nodes: new PackedNodes(frame: instance.Geometry.Frames[entry.Braid], nodes: instance.Geometry.Nodes), origin: triangles.Origin, start: entry.Node, counters: counters);
                if (triangles.Hit >= 0) {
                    Instance = entry.Instance;
                    Triangle = triangles.Hit;
                    if (any) { return true; }
                }
            }

            return false;
        }
    }
    // A geometry's leaves: its triangles, Möller-Trumbore and two-sided, since a probe inside geometry must see the back
    // faces it would otherwise leak through. `leaving` keeps only the faces the ray leaves through, those whose outward
    // normal (the winding's cross product in the mesh's frame) points along the ray. KEEP IN SYNC with sdfProbeWalk.
    private struct TriangleLeaves(Geometry geometry, ReadOnlyMemory<Vector3> positions, ReadOnlyMemory<uint> indices, Vector3 origin, Vector3 direction, bool any, bool leaving) : ILeaves {
        public readonly Vector3 Origin = origin;
        public readonly Vector3 Direction = direction;
        public int Hit = -1;

        public bool Visit(int first, int count, ref float distance) {
            var triangles = geometry.Triangles;

            for (var index = first; (index < (first + count)); index++) {
                Geometry.Corner(e1: out var e1, e2: out var e2, indices: indices.Span, positions: positions.Span, triangle: triangles[index], v0: out var v0);
                if (leaving && (Vector3.Dot(vector1: Vector3.Cross(vector1: e1, vector2: e2), vector2: Direction) <= 0f)) { continue; }
                if (HitTriangle(distance: out var t, e1: e1, e2: e2, maximum: distance, v0: v0)) {
                    distance = t;
                    Hit = triangles[index];
                    if (any) { return true; }
                }
            }

            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool HitTriangle(Vector3 v0, Vector3 e1, Vector3 e2, float maximum, out float distance) {
            distance = 0f;

            var p = Vector3.Cross(vector1: Direction, vector2: e2);
            var determinant = Vector3.Dot(vector1: e1, vector2: p);

            if (MathF.Abs(x: determinant) < 1.0e-12f) { return false; }

            var inverse = (1f / determinant);
            var s = (Origin - v0);
            var u = (Vector3.Dot(vector1: s, vector2: p) * inverse);

            if ((u < 0f) || (u > 1f)) { return false; }

            var q = Vector3.Cross(vector1: s, vector2: e1);
            var v = (Vector3.Dot(vector1: Direction, vector2: q) * inverse);

            if ((v < 0f) || ((u + v) > 1f)) { return false; }

            distance = (Vector3.Dot(vector1: e2, vector2: q) * inverse);
            return ((distance > 1.0e-4f) && (distance < maximum));
        }
    }
    // A geometry's identity: the mesh whose positions and indices it traces (a mesh renumbered into another program's
    // materials names the mesh it was renumbered from, SdfMesh.GeometrySource, so its draws take the same geometry and
    // read their own triangle materials of that level) and the level it traces.
    internal readonly record struct GeometryKey(SdfMesh Source, int Level) {
        // The mesh's coarsest level whose measured error lies within `error` (SdfMeshLevel.Error, in the mesh's object
        // units; a level's vertices are the mesh's own, so it moves the surface by no more than that), else its own
        // triangles, level zero. Zero traces level zero always.
        public static GeometryKey Of(SdfMesh mesh, float error) {
            var levels = mesh.Levels;
            var source = (mesh.GeometrySource ?? mesh);

            for (var level = levels.Count; (level > 0); level--) {
                if (levels[(level - 1)].Error <= error) { return new(Level: level, Source: source); }
            }
            return new(Level: 0, Source: source);
        }

        // A mesh is one by reference: the record's value equality would compare its storage's views field by field.
        public bool Equals(GeometryKey other) => (ReferenceEquals(objA: Source, objB: other.Source) && (Level == other.Level));
        public override int GetHashCode() => HashCode.Combine(value1: RuntimeHelpers.GetHashCode(o: Source), value2: Level);
    }

    /// <summary>Estimates what a static draw of a mesh adds to the probe scenes' words before any scene builds it: its
    /// geometry's block (<see cref="Geometry.GpuWords"/>), shared by every draw of the mesh, and the instance's part of a
    /// scene's prefix. The block is the built geometry's where a scene built one over the same buffers; otherwise a
    /// hierarchy over the traced level's triangles (<see cref="GeometryKey.Of"/>), one leaf position a triangle, full
    /// leaves (the build fills a leaf before it splits, <see cref="LeafTriangles"/>) under a binary tree of packed nodes,
    /// and a frame a braid. A triangle the build splits into several leaf positions (a long thin one) adds words the
    /// estimate leaves out.</summary>
    /// <param name="mesh">The mesh a static draw draws or traces.</param>
    /// <param name="error">The most, in metres, the traced level may move the surface (<see cref="SdfMeshIrradiance.TraceError"/>).</param>
    /// <returns>The geometry the draw traces, its block's words, and the words its instance adds to a prefix.</returns>
    internal static (GeometryKey Key, long GeometryWords, long InstanceWords) EstimateGpuWords(SdfMesh mesh, float error) {
        var key = GeometryKey.Of(error: error, mesh: mesh);
        var triangles = (long)mesh.LevelOf(level: key.Level).TriangleCount;
        var braids = Math.Max(val1: 1L, val2: triangles.CeilingDivide(divisor: BraidTriangles));
        // The top level holds an entry a braid under about as many inner nodes.
        var instance = (SdfMeshProbeTrace.InstanceWords + (braids * (SdfMeshProbeTrace.EntryWords + (2L * SdfMeshProbeTrace.NodeWords))));

        if (Geometry.SharedGpuWordsOf(key: key) is { } built) { return (key, built, instance); }

        var nodes = Math.Max(val1: 1L, val2: ((2L * triangles.CeilingDivide(divisor: LeafTriangles)) - 1L));

        return (key, ((triangles + (nodes * SdfMeshProbeTrace.PackedNodeWords)) + (braids * SdfMeshProbeTrace.FrameWords)), instance);
    }

    // The world bounds of a box in a draw's frame: its eight corners carried out through the draw's transform.
    private static (Vector3 Low, Vector3 High) Bounds(Matrix4x4 matrix, Vector3 low, Vector3 high) {
        var lowest = new Vector3(value: float.PositiveInfinity);
        var highest = new Vector3(value: float.NegativeInfinity);

        for (var corner = 0; (corner < 8); corner++) {
            var point = Vector3.Transform(
                matrix: matrix,
                position: new Vector3(
                    x: (((corner & 1) == 0) ? low.X : high.X),
                    y: (((corner & 2) == 0) ? low.Y : high.Y),
                    z: (((corner & 4) == 0) ? low.Z : high.Z)
                )
            );

            lowest = Vector3.Min(value1: lowest, value2: point);
            highest = Vector3.Max(value1: highest, value2: point);
        }

        return (lowest, highest);
    }

    // A top-level primitive: one braid subtree (its root node) of one draw's geometry.
    // A top-level leaf: a draw, the root node of one of its geometry's braids, and that braid's ordinal (its frame).
    private readonly record struct Entry(int Instance, int Node, int Braid);
    // One draw: its geometry, its transform and the transform's inverse (world to the mesh's frame), the matrix that
    // carries a normal of the mesh's frame to world space with the winding the transform gives it, its program material
    // base and its mesh's triangle materials.
    private readonly struct Instance {
        public required SdfMesh Mesh { get; init; }
        public required Geometry Geometry { get; init; }
        public required Matrix4x4 ObjectToWorld { get; init; }
        public required Matrix4x4 WorldToObject { get; init; }
        public required Matrix4x4 NormalToWorld { get; init; }
        public required bool Identity { get; init; }
        // Whether the mesh encloses a solid, outward faces wound counter-clockwise through a transform that keeps the
        // winding (SdfMeshDraw.EnclosesSolid): a ray toward a light is blocked only where it leaves it (TriangleLeaves).
        public required bool Solid { get; init; }
        public required int Material { get; init; }
        // The draw itself, which a finding about it names (its identity, piece, tier and band).
        public required SdfMeshDraw Draw { get; init; }

        // The contour's precision about a triangle: half the bake cell's diagonal, and the error of the level the geometry
        // traces in place of the mesh's own triangles, each carried out through the draw's transform.
        public float BakeHalfDiagonal { get; init; }

        public bool TryReuse(in SdfMeshDraw draw, Geometry geometry, out Instance instance) {
            if (!ReferenceEquals(Geometry, geometry) || !ReferenceEquals(Mesh, draw.Mesh) ||
                ObjectToWorld != draw.FixedPlacement) {
                instance = default;
                return false;
            }
            instance = this with { Draw = draw, Material = draw.Material, Solid = draw.EnclosesSolid };
            return true;
        }

        // A draw whose transform has no inverse (a zero scale) draws nothing a ray can meet.
        public static bool TryCreate(in SdfMeshDraw draw, Geometry geometry, out Instance instance) {
            var matrix = draw.FixedPlacement;

            instance = default;
            if (!Matrix4x4.Invert(matrix: matrix, result: out var inverse)) { return false; }

            // Edges carried through the transform cross to det(M) times the normal carried by the inverse transpose.
            var normalToWorld = Matrix4x4.Transpose(matrix: inverse);

            if (matrix.GetDeterminant() < 0f) { normalToWorld *= -1f; }
            instance = new Instance {
                Mesh = draw.Mesh,
                Geometry = geometry,
                Identity = matrix.IsIdentity,
                Solid = draw.EnclosesSolid,
                Material = draw.Material,
                Draw = draw,
                NormalToWorld = normalToWorld,
                ObjectToWorld = matrix,

                WorldToObject = inverse,
                BakeHalfDiagonal = ((0.5f * Vector3.TransformNormal(draw.Mesh.BakeCell, matrix).Length()) +
                    (geometry.Error * MathF.Max(x: new Vector3(x: matrix.M11, y: matrix.M12, z: matrix.M13).Length(), y: MathF.Max(x: new Vector3(x: matrix.M21, y: matrix.M22, z: matrix.M23).Length(), y: new Vector3(x: matrix.M31, y: matrix.M32, z: matrix.M33).Length())))),
            };
            return true;
        }
        public Vector3 NormalOf(int triangle) {
            Geometry.Corner(e1: out var e1, e2: out var e2, index: triangle, v0: out _);

            var normal = Vector3.Cross(vector1: e1, vector2: e2);

            if (!Identity) { normal = Vector3.TransformNormal(matrix: NormalToWorld, normal: normal); }

            var length = normal.Length();

            return ((length > 0f) ? (normal / length) : Vector3.UnitY);
        }
        public int MaterialOf(int triangle) {
            var offsets = Mesh.MaterialOffsets(Geometry.Level);
            if (offsets.Length == 1) { return Material + (int)offsets[0]; }
            using var held = Mesh.Hold();
            var materials = held.LevelMaterials(Geometry.Level).Span;
            return Material + (materials.IsEmpty ? 0 : (int)materials[triangle]);
        }
    }
    // One geometry's triangles in its mesh's frame, in leaf order under its own hierarchy: the mesh triangle each leaf
    // position holds, read through the mesh's own positions and indices rather than a copy of them, and the hierarchy's
    // braid subtrees: the widest nodes at most BraidTriangles wide, which together hold every leaf position once. A
    // triangle whose box is loose about it (a long thin one a merged polygon leaves, SdfMeshPlanarMerge) holds several
    // leaf positions, each bounded by a piece of it, so a ray tests it only where it passes near.
    internal sealed class Geometry(MemoryAccount.Owner storage, RentedScope copies) : TraceRows {
        // Every geometry a scene holds, by its mesh's buffers, across every residency in the process: a second scene of
        // a world (its meshes the same SdfMesh objects, which the mesh region store places once) takes the first's
        // geometry instead of building its hierarchy again. A geometry leaves at its last release.
        // Invariant: a claim is taken only on a geometry whose claims stand above zero (TryAcquireShared's exchange),
        // so a geometry whose last release has begun is never handed out, and its storage goes exactly once.
        private static readonly Dictionary<GeometryKey, Geometry> SharedGeometries = [];
        private static readonly Lock SharedGate = new();

        private ClaimCount m_claims = new(claims: 1);
        private GeometryKey? m_sharedAs;

        // The words of the GPU block of the geometry a scene built over the same mesh buffers, or null when none stands.
        internal static int? SharedGpuWordsOf(GeometryKey key) {
            lock (SharedGate) {
                return (SharedGeometries.TryGetValue(key: key, value: out var geometry) ? geometry.GpuWords : null);
            }
        }
        // Takes a claim on the geometry another scene built over the same mesh buffers; false when none stands.
        internal static bool TryAcquireShared(GeometryKey key, [NotNullWhen(true)] out Geometry? geometry) {
            lock (SharedGate) {
                if (SharedGeometries.TryGetValue(key: key, value: out geometry) && geometry.m_claims.TryAcquire()) { return true; }
            }
            geometry = null;
            return false;
        }
        // Offers a geometry a scene build just made to every later build over the same mesh buffers.
        internal static void Share(GeometryKey key, Geometry geometry) {
            lock (SharedGate) {
                geometry.m_sharedAs = key;
                SharedGeometries[key] = geometry;
            }
        }
        internal void Acquire() => m_claims.Acquire(owner: this);
        internal void Release() {
            if (!m_claims.Release()) { return; }
            if (m_sharedAs is { } key) {
                lock (SharedGate) {
                    if (SharedGeometries.TryGetValue(key: key, value: out var listed) && ReferenceEquals(objA: listed, objB: this)) { _ = SharedGeometries.Remove(key: key); }
                }
            }
            // A GPU placement can still use the geometry as an identity after its last scene reader leaves.
            Close();
            (m_braids, m_frames) = (default, default);

            // The copies hold every table of the geometry, each charged to the owner's native row.
            copies.Dispose();
            ReleaseStorage(storage);
            m_mesh.Release(cached: true);
        }

        // The hierarchy's tables, native storage of the geometry's copies; empty once its last claim is released.
        private ReadOnlyMemory<int> m_braids;
        private ReadOnlyMemory<BraidFrame> m_frames;
        private OwnedBuffer<PackedNode> m_nodes = null!;
        private OwnedBuffer<int> m_triangles = null!;
        public int NodeCount { get; private init; }
        public int OrdinalCount { get; private init; }
        public long HierarchyBytes => Present ? NodeCount * (long)Unsafe.SizeOf<PackedNode>() + (long)OrdinalCount * sizeof(int) : 0;
        public long DescriptorBytes => m_frames.Length * (long)Unsafe.SizeOf<BraidFrame>() + (long)m_braids.Length * sizeof(int);
        public int GpuWords => checked(NodeCount * SdfMeshProbeTrace.PackedNodeWords + OrdinalCount + m_frames.Length * SdfMeshProbeTrace.FrameWords);

        protected override void Free() {
            m_nodes.Free();
            m_triangles.Free();
        }

        protected override bool Rebuild() {
            using var workspace = CreateWorkspace(storage.Account);
            if (!workspace.TryReserveWorkspace(WorkspaceBytes(OrdinalCount, sizeof(int)), SdfGpuWork.WorkspaceWindow)) { return false; }
            using var scratch = new RentedScope(owner: workspace, allocator: copies.Allocator);

            return Build(new GeometryKey(Mesh, Level), Mesh, workspace, storage, scratch, default, this) is not null;
        }

        public ReadOnlySpan<int> Braids => m_braids.Span;
        // Each braid's frame, in the order of Braids; every node of a braid's subtree is packed in it.
        public ReadOnlySpan<BraidFrame> Frames => m_frames.Span;
        public required int Count { get; init; }
        // The level of its mesh the geometry traces (zero for the mesh's own triangles), that level's first triangle in
        // the mesh's levelled numbering (the region lays each level's indices and materials after the finer levels',
        // SdfMeshRegion.WriteMesh), and the level's measured error in the mesh's object units.
        public int Level { get; init; }
        public int FirstTriangle { get; init; }
        public float Error { get; init; }
        // The mesh whose buffers the geometry reads. The geometry holds a claim on it from its making to its last release,
        // so every holder of a geometry claim, a build that borrowed it from another scene included (TryAcquireShared),
        // reads a mesh that stands: a second scene's draws may name another mesh of the same buffers (a renumbered
        // variant, SdfMesh.GeometrySource), whose claims never pin this one. A cached claim, so the draws' claims decide
        // whether the mesh counts as live.
        public required SdfMesh Mesh { get => m_mesh; init => m_mesh = value.Acquire(cached: true); }
        private readonly SdfMesh m_mesh = null!;
        public ReadOnlySpan<PackedNode> Nodes => m_nodes.GetSpan();

        public ReadOnlySpan<int> Triangles => m_triangles.GetSpan();
        public int Depth { get; init; }
        public int MedianSplits { get; init; }

        // The leaf position's triangle as its first corner and its two edges from it, the terms the ray test reads.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Corner(ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices, int triangle, out Vector3 v0, out Vector3 e1, out Vector3 e2) {
            var first = (3 * triangle);

            v0 = positions[((int)indices[first])];
            e1 = (positions[((int)indices[(first + 1)])] - v0);
            e2 = (positions[((int)indices[(first + 2)])] - v0);
        }
        public void Corner(int index, out Vector3 v0, out Vector3 e1, out Vector3 e2) {
            using var held = Mesh.Hold();
            if (!held.Readable) { v0 = e1 = e2 = default; return; }
            Corner(e1: out e1, e2: out e2, indices: held.LevelIndices(Level).Span, positions: held.Positions.Span, triangle: index, v0: out v0);
        }
        // Null when the mesh's traced level reads as nothing: a level the collapse emptied, or a mesh whose store could
        // not restore its planes (SdfMesh.Lost), which reads empty through its hold and whose group bakes again. Such a
        // mesh occludes nothing in this build, and the scene leaves its draws out.
        public static Geometry? Build(GeometryKey key, SdfMesh mesh, MemoryAccount.Owner workspace, IAllocator? allocator, ForkTarget fork) {
            var storage = workspace.Account.CreateOwner(name: "sdf.mesh-gi.trace-scene", memoryClass: MemoryClass.Elastic);
            var copies = new RentedScope(owner: storage, allocator: allocator);
            Geometry? geometry;

            try { geometry = Build(key, mesh, workspace, storage, copies, fork); }
            catch {
                copies.Dispose();
                ReleaseStorage(storage);
                throw;
            }
            if (geometry is null) {
                copies.Dispose();
                ReleaseStorage(storage);
            }
            return geometry;
        }

        private static Geometry? Build(GeometryKey key, SdfMesh mesh, MemoryAccount.Owner workspace, MemoryAccount.Owner storage, RentedScope copies, ForkTarget fork, Geometry? refill = null) {
            var level = key.Level;
            var first = 0;

            for (var finer = 0; (finer < level); finer++) { first += ((finer == 0) ? mesh.TriangleCount : mesh.Levels[(finer - 1)].TriangleCount); }

            var error = ((level == 0) ? 0f : mesh.Levels[(level - 1)].Error);
            // Build over the shared mesh planes under one hold. Only the hierarchy survives the build; subsequent CPU
            // queries borrow the same traced level, so no scene retains a second representation of its mesh payload.
            using var held = mesh.Hold();
            var compact = held.Positions;
            var traced = held.LevelIndices(level);
            var count = (traced.Length / 3);

            if (count == 0) { return null; }

            var chunks = count.CeilingDivide(divisor: ParallelPrimitives);
            var pieces = new Pieces?[chunks];

            try {
                // Each chunk's pieces in triangle order, joined in chunk order, so a geometry builds alike on every run.
                Chunked(count: count, fork: fork, body: (start, end) => {
                    var positions = compact.Span;
                    var indices = traced.Span;
                    var own = pieces[(start / ParallelPrimitives)] = new Pieces(capacity: (end - start), workspace: workspace);

                    for (var index = start; (index < end); index++) {
                        own.Add(a: positions[((int)indices[(3 * index)])], b: positions[((int)indices[((3 * index) + 1)])], c: positions[((int)indices[((3 * index) + 2)])], depth: 0, triangle: index);
                    }
                });

                var total = 0;

                foreach (var piece in pieces) { total += piece!.Count; }

                // Build workspace only, native: the hierarchy keeps none of these past its build.
                using var lows = OwnedBuffer<Vector3>.OfLength(allocator: null, clear: false, length: total, observer: workspace);
                using var highs = OwnedBuffer<Vector3>.OfLength(allocator: null, clear: false, length: total, observer: workspace);
                using var owners = OwnedBuffer<int>.OfLength(allocator: null, clear: false, length: total, observer: workspace);
                var at = 0;

                foreach (var piece in pieces) { at += piece!.MoveTo(at: at, highs: highs.GetSpan(), lows: lows.GetSpan(), owners: owners.GetSpan()); }

                var (nodes, frames, order, braids, depth, medians) = Hierarchy.BuildPacked(workspace: workspace, copies: copies, into: refill?.m_nodes, braid: BraidTriangles, count: total, highs: highs, leaf: LeafTriangles, lows: lows, name: $"mesh GI geometry ({count} triangles)", fork: fork);

                using (order) {
                    if (refill is not null && (nodes.Length != refill.NodeCount || total != refill.OrdinalCount ||
                        !braids.GetSpan().SequenceEqual(refill.Braids) || !frames.GetSpan().SequenceEqual(refill.Frames))) {
                        throw new InvalidOperationException("Reconstructed trace geometry disagrees with its device layout.");
                    }
                    var triangles = refill?.m_triangles ?? copies.RentList<int>();
                    triangles.Resize(length: total, clear: false, preserve: false);
                    var into = triangles.GetSpan();
                    var ordered = order.GetSpan();
                    var from = owners.GetSpan();

                    for (var index = 0; (index < total); index++) { into[index] = from[ordered[index]]; }

                    if (refill is not null) { return refill; }
                    var geometry = new Geometry(storage, copies) { NodeCount = nodes.Length, OrdinalCount = total, Count = count, Level = level, FirstTriangle = first, Error = error, Mesh = mesh, Depth = depth, MedianSplits = medians };

                    (geometry.m_braids, geometry.m_frames, geometry.m_nodes, geometry.m_triangles) = (braids.Memory, frames.Memory, nodes, triangles);

                    return geometry;
                }
            } finally {
                foreach (var piece in pieces) { piece?.Dispose(); }
            }
        }

        private static void Chunked(int count, ForkTarget fork, Action<int, int> body) {
            if (count < ParallelPrimitives) {
                body(arg1: 0, arg2: count);
                return;
            }
            fork.Run(partitions: count.CeilingDivide(divisor: ParallelPrimitives), body: chunk => body(arg1: (chunk * ParallelPrimitives), arg2: Math.Min(val1: count, val2: ((chunk + 1) * ParallelPrimitives))));
        }

        // The boxes a run of triangles enters the hierarchy as, each with the triangle it bounds a piece of: a triangle
        // whose box's surface is more than LooseBox times its own area halves across its longest edge, down to MaxSplits
        // halvings, and a piece is boxed as its own triangle is. A flat right triangle along two axes, the tightest a box
        // holds, reads 4; a long thin triangle across a face reads its length over its width.
        // Its storage is native build workspace, freed when MoveTo copies it out or the build disposes it.
        private sealed class Pieces : IDisposable {
            private const float LooseBox = 64f;
            private const int MaxSplits = 6;

            private readonly OwnedBuffer<Vector3> m_lows;
            private readonly OwnedBuffer<Vector3> m_highs;
            private readonly OwnedBuffer<int> m_owners;

            public Pieces(int capacity, MemoryAccount.Owner workspace) {
                m_lows = new OwnedBuffer<Vector3>(allocator: null, capacity: capacity, observer: workspace);
                m_highs = new OwnedBuffer<Vector3>(allocator: null, observer: workspace);
                m_owners = new OwnedBuffer<int>(allocator: null, observer: workspace);
                try {
                    m_highs.Reserve(capacity: capacity);
                    m_owners.Reserve(capacity: capacity);
                } catch {
                    Dispose();
                    throw;
                }
            }

            public int Count => m_owners.Length;

            public void Add(Vector3 a, Vector3 b, Vector3 c, int triangle, int depth) {
                var low = Vector3.Min(value1: a, value2: Vector3.Min(value1: b, value2: c));
                var high = Vector3.Max(value1: a, value2: Vector3.Max(value1: b, value2: c));
                var area = (0.5f * Vector3.Cross(vector1: (b - a), vector2: (c - a)).Length());
                var size = (high - low);
                var surface = (2f * (((size.X * size.Y) + (size.Y * size.Z)) + (size.Z * size.X)));

                if ((depth >= MaxSplits) || !(area > 0f) || (surface <= (LooseBox * area))) {
                    m_lows.Add(item: low);
                    m_highs.Add(item: high);
                    m_owners.Add(item: triangle);
                    return;
                }

                var (ab, bc, ca) = (Vector3.DistanceSquared(value1: a, value2: b), Vector3.DistanceSquared(value1: b, value2: c), Vector3.DistanceSquared(value1: c, value2: a));

                if ((ab >= bc) && (ab >= ca)) {
                    var middle = ((a + b) * 0.5f);

                    Add(a: a, b: middle, c: c, depth: (depth + 1), triangle: triangle);
                    Add(a: middle, b: b, c: c, depth: (depth + 1), triangle: triangle);
                } else if (bc >= ca) {
                    var middle = ((b + c) * 0.5f);

                    Add(a: a, b: b, c: middle, depth: (depth + 1), triangle: triangle);
                    Add(a: a, b: middle, c: c, depth: (depth + 1), triangle: triangle);
                } else {
                    var middle = ((c + a) * 0.5f);

                    Add(a: a, b: b, c: middle, depth: (depth + 1), triangle: triangle);
                    Add(a: middle, b: b, c: c, depth: (depth + 1), triangle: triangle);
                }
            }
            // Copies the pieces to `at` of the build's columns, frees their storage and returns how many there were.
            public int MoveTo(Span<Vector3> lows, Span<Vector3> highs, Span<int> owners, int at) {
                var count = Count;

                m_lows.GetSpan().CopyTo(destination: lows[at..]);
                m_highs.GetSpan().CopyTo(destination: highs[at..]);
                m_owners.GetSpan().CopyTo(destination: owners[at..]);
                Dispose();
                return count;
            }
            public void Dispose() {
                m_lows.Dispose();
                m_highs.Dispose();
                m_owners.Dispose();
            }
        }
    }
    // A binned surface-area hierarchy over primitive bounds, its wide ranges' children built in parallel. Its nodes
    // are written into chunks allocated as the build reaches them, since the bound a range can need (2n - 1 nodes) is
    // several times what a build of leaves several primitives wide uses; the result is copied out at its size and the
    // chunks, like the centroids, are freed, so a build leaves only what the scene keeps. Every table is native, charged
    // to the build's workspace owner. The volume's change trees (SdfMeshIrradiance.ChangeTree) build over the changed
    // draws' boxes with it too.
    internal sealed class Hierarchy {
        private const int ChunkMask = ((1 << ChunkShift) - 1);
        private const int ChunkShift = 16;

        private readonly OwnedBuffer<Vector3> m_lows;
        private readonly OwnedBuffer<Vector3> m_highs;
        private readonly OwnedBuffer<Vector3> m_centroids;
        private readonly OwnedBuffer<int> m_order;
        private readonly OwnedBuffer<Node>?[] m_chunks;
        private readonly int m_capacity;
        private readonly int m_leaf;
        private readonly int m_braid;
        // Each braid's node and the first leaf position it holds: the position orders the braids, since a parallel build
        // numbers its nodes in whatever order its tasks reach them, and the top level that indexes the braids is built
        // over them in this order.
        private readonly List<(int First, int Node)> m_braids = [];

        private int m_nodeCount = 1;
        private int m_medianSplits;
        private string m_name = "";

        private readonly IAllocationObserver? m_workspace;
        // Where the two halves of a node over ParallelPrimitives fork (BuildChildrenInParallel).
        private readonly ForkTarget m_fork;

        private Hierarchy(IAllocationObserver? workspace, OwnedBuffer<Vector3> lows, OwnedBuffer<Vector3> highs, int count, int leaf, int braid, ForkTarget fork) {
            m_workspace = workspace;
            m_fork = fork;
            m_lows = lows;
            m_highs = highs;
            m_leaf = leaf;
            m_braid = braid;
            m_capacity = Math.Max(val1: 1, val2: ((2 * count) - 1));
            m_chunks = new OwnedBuffer<Node>?[(((m_capacity - 1) >> ChunkShift) + 1)];
            m_centroids = OwnedBuffer<Vector3>.OfLength(allocator: null, clear: false, length: count, observer: workspace);
            try {
                m_order = OwnedBuffer<int>.OfLength(allocator: null, clear: false, length: count, observer: workspace);
            } catch {
                m_centroids.Dispose();
                throw;
            }

            var centroids = m_centroids.GetSpan();
            var order = m_order.GetSpan();
            var lowAt = lows.GetSpan();
            var highAt = highs.GetSpan();

            for (var index = 0; (index < count); index++) {
                centroids[index] = ((lowAt[index] + highAt[index]) * 0.5f);
                order[index] = index;
            }
        }

        // The nodes, root first, written into `nodes`, whose length becomes their count; the primitive each of the first
        // count leaf positions holds, in a buffer the caller disposes; over the first count primitives of the bounds.
        public static (int NodeCount, OwnedBuffer<int> Order, int Depth, int MedianSplits) Build(OwnedBuffer<Vector3> lows, OwnedBuffer<Vector3> highs, int count, int leaf, int braid, string name, OwnedBuffer<Node> nodes, IAllocationObserver? workspace = null, ForkTarget fork = default) =>
            Build(braid: braid, count: count, highs: highs, leaf: leaf, lows: lows, name: name, workspace: workspace, fork: fork, take: hierarchy => hierarchy.CopyNodes(into: nodes));
        // As Build, with each braid's subtree packed in that braid's frame straight from the build's chunks, and the braids'
        // root nodes in the order of their first leaf positions: the nodes, frames and braids are buffers of `copies`.
        public static (OwnedBuffer<PackedNode> Nodes, OwnedBuffer<BraidFrame> Frames, OwnedBuffer<int> Order, OwnedBuffer<int> Braids, int Depth, int MedianSplits) BuildPacked(IAllocationObserver workspace, RentedScope copies, OwnedBuffer<PackedNode>? into, OwnedBuffer<Vector3> lows, OwnedBuffer<Vector3> highs, int count, int leaf, int braid, string name, ForkTarget fork) {
            (OwnedBuffer<PackedNode> Nodes, OwnedBuffer<BraidFrame> Frames, OwnedBuffer<int> Braids) packed = default;
            var (_, order, depth, medians) = Build(braid: braid, count: count, highs: highs, leaf: leaf, lows: lows, name: name, workspace: workspace, fork: fork, take: hierarchy => packed = hierarchy.Pack(copies: copies, into: into));

            return (packed.Nodes!, packed.Frames!, order, packed.Braids!, depth, medians);
        }
        private static (int NodeCount, OwnedBuffer<int> Order, int Depth, int MedianSplits) Build(OwnedBuffer<Vector3> lows, OwnedBuffer<Vector3> highs, int count, int leaf, int braid, string name, IAllocationObserver? workspace, ForkTarget fork, Action<Hierarchy> take) {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value: leaf, other: Node.MaxCount);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value: count, other: Math.Min(val1: lows.Length, val2: highs.Length));

            var hierarchy = new Hierarchy(workspace: workspace, braid: braid, count: count, fork: fork, highs: highs, leaf: leaf, lows: lows) { m_name = name };
            var handed = false;

            try {
                var depth = hierarchy.BuildNode(count: count, first: 0, node: 0, wide: true, depth: 0);

                hierarchy.m_braids.Sort();
                take(hierarchy);
                handed = true;
                return (hierarchy.m_nodeCount, hierarchy.m_order, depth, hierarchy.m_medianSplits);
            } finally {
                hierarchy.ReturnWorkspace();
                if (!handed) { hierarchy.m_order.Dispose(); }
            }
        }
        // Packs each braid's subtree in that braid's frame (its root's box); the nodes above the braids, which no walk
        // reads (the top level enters a geometry at its braids), are packed in the root's frame.
        private (OwnedBuffer<PackedNode> Nodes, OwnedBuffer<BraidFrame> Frames, OwnedBuffer<int> Braids) Pack(RentedScope copies, OwnedBuffer<PackedNode>? into) {
            var packedNodes = into ?? copies.RentList<PackedNode>();
            packedNodes.Resize(length: m_nodeCount, clear: false, preserve: false);
            var packedFrames = copies.Buffer<BraidFrame>(length: m_braids.Count);
            var packedBraids = copies.Buffer<int>(length: m_braids.Count);
            WriteTree(nodes: default, packed: packedNodes.GetSpan(), frames: packedFrames.GetSpan(), braids: packedBraids.GetSpan());
            return (packedNodes, packedFrames, packedBraids);
        }

        // A node's storage, its chunk allocated by the first build task to reach it.
        private ref Node At(int node) {
            var index = (node >> ChunkShift);
            var chunk = Volatile.Read(location: ref m_chunks[index]);

            if (chunk is null) {
                lock (m_chunks) {
                    chunk = m_chunks[index];
                    if (chunk is null) {
                        chunk = OwnedBuffer<Node>.OfLength(allocator: null, clear: false, length: Math.Min(val1: (1 << ChunkShift), val2: (m_capacity - (index << ChunkShift))), observer: m_workspace);
                        Volatile.Write(location: ref m_chunks[index], value: chunk);
                    }
                }
            }

            return ref chunk[node & ChunkMask];
        }
        private void CopyNodes(OwnedBuffer<Node> into) {
            into.Resize(clear: false, length: m_nodeCount, preserve: false);
            WriteTree(nodes: into.GetSpan(), packed: default, frames: default, braids: default);
        }

        // Parallel builders reserve sibling pairs in completion order. The device can still name the
        // earlier build's braid roots, and an interrupted upload can already have sent a prefix of a
        // block. Assign addresses in left-first tree order for both the original and every refill.
        // Each child pair stays adjacent. Leaf ordinals already follow the partition order.
        private void WriteTree(Span<Node> nodes, Span<PackedNode> packed, Span<BraidFrame> frames, Span<int> braids) {
            Span<(int Source, int Target, int Braid)> stack = stackalloc (int, int, int)[StackDepth];
            var whole = packed.IsEmpty ? default : BraidFrame.Over(high: At(node: 0).High, low: At(node: 0).Low);
            var nextBraid = 0;
            var nextPair = 1;
            var top = 0;

            stack[top++] = (0, 0, -1);
            while (top > 0) {
                var (source, target, braid) = stack[--top];
                var node = At(node: source);

                if (nextBraid < braids.Length && m_braids[nextBraid].Node == source) {
                    braid = nextBraid++;
                    braids[braid] = target;
                    frames[braid] = BraidFrame.Over(high: node.High, low: node.Low);
                }
                if (node.Count == 0 && node.First > source) {
                    var child = node.First;
                    node.Link(first: nextPair, count: 0);
                    stack[top++] = (child + 1, nextPair + 1, braid);
                    stack[top++] = (child, nextPair, braid);
                    nextPair += 2;
                }
                if (packed.IsEmpty) {
                    nodes[target] = node;
                } else {
                    var frame = braid < 0 ? whole : frames[braid];
                    packed[target] = PackedNode.Of(frame: in frame, node: in node);
                }
            }
            if (nextPair != m_nodeCount || nextBraid != braids.Length) {
                throw new InvalidOperationException("The trace tree did not cover every node and braid.");
            }
        }
        private void ReturnWorkspace() {
            m_centroids.Dispose();
            for (var index = 0; (index < m_chunks.Length); index++) {
                m_chunks[index]?.Dispose();
                m_chunks[index] = null;
            }
        }
        // Builds a node over a range of the order; wide says its parent, if any, is wider than the braid width.
        private int BuildNode(int node, int first, int count, bool wide, int depth) {
            var levelsLeft = StackDepth - 2 - depth;
            var leaves = ((long)count).CeilingDivide(divisor: m_leaf);
            var balanced = leaves <= 1 ? 0 : BitOperations.Log2((ulong)(leaves - 1)) + 1;
            if (levelsLeft < balanced) {
                throw new InvalidOperationException($"{m_name}: {count} primitives cannot fit within the mesh GI hierarchy depth bound {StackDepth - 2}.");
            }
            if (wide && (count <= m_braid)) {
                lock (m_braids) { m_braids.Add(item: (first, node)); }
            }

            var order = m_order.GetSpan();
            var lows = m_lows.GetSpan();
            var highs = m_highs.GetSpan();
            var centroids = m_centroids.GetSpan();
            var low = new Vector3(value: float.PositiveInfinity);
            var high = new Vector3(value: float.NegativeInfinity);
            var centroidLow = low;
            var centroidHigh = high;

            for (var index = first; (index < (first + count)); index++) {
                var primitive = order[index];

                low = Vector3.Min(value1: low, value2: lows[primitive]);
                high = Vector3.Max(value1: high, value2: highs[primitive]);
                centroidLow = Vector3.Min(value1: centroidLow, value2: centroids[primitive]);
                centroidHigh = Vector3.Max(value1: centroidHigh, value2: centroids[primitive]);
            }

            ref var built = ref At(node: node);

            built.Low = low;
            built.High = high;

            if (count <= m_leaf) {
                built.Link(count: count, first: first);
                return depth;
            }

            // Once only a balanced tree fits, a surface-area split may no longer spend another level.
            var median = levelsLeft == balanced;
            int mid;
            if (median) {
                order.Slice(start: first, length: count).Sort(comparer: new CentroidOrder(Axis: LongestAxis(centroidHigh - centroidLow), Centroids: m_centroids));
                mid = first + count / 2;
                Interlocked.Increment(ref m_medianSplits);
            } else {
                mid = Split(centroidHigh: centroidHigh, centroidLow: centroidLow, count: count, first: first);
            }
            var child = (Interlocked.Add(location1: ref m_nodeCount, value: 2) - 2);

            built.Link(count: 0, first: child);
            var wider = (count > m_braid);

            if (count >= ParallelPrimitives) {
                return BuildChildrenInParallel(child: child, count: count, first: first, mid: mid, wide: wider, depth: depth + 1);
            }
            return Math.Max(BuildNode(count: (mid - first), first: first, node: child, wide: wider, depth: depth + 1),
                BuildNode(count: ((first + count) - mid), first: mid, node: (child + 1), wide: wider, depth: depth + 1));
        }
        // Apart from BuildNode, since the closure its two branches share is made on entry to the method holding them, and
        // nearly every node builds its children in line.
        private int BuildChildrenInParallel(int child, int first, int count, int mid, bool wide, int depth) {
            var left = 0;
            var right = 0;
            m_fork.Run(partitions: 2, body: half => {
                if (half == 0) {
                    left = BuildNode(count: (mid - first), first: first, node: child, wide: wide, depth: depth);
                } else {
                    right = BuildNode(count: ((first + count) - mid), first: mid, node: (child + 1), wide: wide, depth: depth);
                }
            });
            return Math.Max(left, right);
        }
        // A binned surface-area split along the centroids' longest axis, which partitions the range in place; an even
        // split when the bins cannot separate them.
        private int Split(int first, int count, Vector3 centroidLow, Vector3 centroidHigh) {
            var extent = (centroidHigh - centroidLow);
            var axis = LongestAxis(extent);
            var axisLow = centroidLow[axis];
            var axisExtent = extent[axis];
            var mid = (first + (count / 2));

            if (axisExtent <= 0f) { return mid; }

            var order = m_order.GetSpan();
            var lows = m_lows.GetSpan();
            var highs = m_highs.GetSpan();
            var centroids = m_centroids.GetSpan();
            Span<int> binCounts = stackalloc int[Bins];
            Span<Vector3> binLows = stackalloc Vector3[Bins];
            Span<Vector3> binHighs = stackalloc Vector3[Bins];

            binLows.Fill(value: new Vector3(value: float.PositiveInfinity));
            binHighs.Fill(value: new Vector3(value: float.NegativeInfinity));
            for (var index = first; (index < (first + count)); index++) {
                var primitive = order[index];
                var bin = BinOf(value: centroids[primitive][axis], low: axisLow, extent: axisExtent);

                binCounts[bin]++;
                binLows[bin] = Vector3.Min(value1: binLows[bin], value2: lows[primitive]);
                binHighs[bin] = Vector3.Max(value1: binHighs[bin], value2: highs[primitive]);
            }

            var bestCost = float.PositiveInfinity;
            var bestSplit = -1;

            for (var split = 1; (split < Bins); split++) {
                var leftCount = 0;
                var rightCount = 0;
                var leftLow = new Vector3(value: float.PositiveInfinity);
                var leftHigh = new Vector3(value: float.NegativeInfinity);
                var rightLow = leftLow;
                var rightHigh = leftHigh;

                for (var bin = 0; (bin < split); bin++) {
                    if (binCounts[bin] == 0) { continue; }
                    leftCount += binCounts[bin];
                    leftLow = Vector3.Min(value1: leftLow, value2: binLows[bin]);
                    leftHigh = Vector3.Max(value1: leftHigh, value2: binHighs[bin]);
                }
                for (var bin = split; (bin < Bins); bin++) {
                    if (binCounts[bin] == 0) { continue; }
                    rightCount += binCounts[bin];
                    rightLow = Vector3.Min(value1: rightLow, value2: binLows[bin]);
                    rightHigh = Vector3.Max(value1: rightHigh, value2: binHighs[bin]);
                }
                if ((leftCount == 0) || (rightCount == 0)) { continue; }

                var cost = ((leftCount * Area(high: leftHigh, low: leftLow)) + (rightCount * Area(high: rightHigh, low: rightLow)));

                if (cost < bestCost) {
                    bestCost = cost;
                    bestSplit = split;
                }
            }
            if (bestSplit <= 0) { return mid; }

            var left = first;
            var right = ((first + count) - 1);

            while (left <= right) {
                if (BinOf(value: centroids[order[left]][axis], low: axisLow, extent: axisExtent) < bestSplit) {
                    left++;
                } else {
                    (order[left], order[right]) = (order[right], order[left]);
                    right--;
                }
            }

            return (((left > first) && (left < (first + count))) ? left : mid);
        }
        // Primitives by centroid along an axis, ties by index: a total order, so any sort leaves one arrangement. A value
        // type passed to the generic span sort, since a lambda here would put its closure on every BuildNode call: the
        // compiler merges a branch's closure scope into the method's.
        private readonly record struct CentroidOrder(OwnedBuffer<Vector3> Centroids, int Axis) : IComparer<int> {
            public int Compare(int x, int y) {
                var order = Centroids[x][Axis].CompareTo(value: Centroids[y][Axis]);

                return ((order != 0) ? order : x.CompareTo(value: y));
            }
        }
        private static int BinOf(float value, float low, float extent) =>
            Math.Clamp(max: (Bins - 1), min: 0, value: ((int)(((value - low) / extent) * Bins)));
        private static int LongestAxis(Vector3 extent) => extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        private static float Area(Vector3 low, Vector3 high) {
            var d = Vector3.Max(value1: (high - low), value2: Vector3.Zero);

            return (((d.X * d.Y) + (d.Y * d.Z)) + (d.Z * d.X));
        }
    }
}
