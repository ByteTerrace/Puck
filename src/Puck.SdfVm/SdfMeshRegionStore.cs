using System.Globalization;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

/// <summary>
/// A presentation's mesh region: the one buffer every residency on a device draws its meshes' words from, so a mesh any
/// number of residencies name is placed, landed and held once. A residency keeps its own draw records and look entries
/// (its tables' draw and entry regions) and names the meshes its entries draw (<see cref="Name"/>), one name an entry,
/// and those its bake is about to draw
/// (<see cref="ReplaceAhead"/>); the store places each named mesh in its arena (<see cref="SdfMeshRegionArena"/>), lands
/// its words through whichever residency's background GPU work takes the job, and answers every residency alike where a
/// mesh lies and whether its words stand (<see cref="TryPlacement"/>, <see cref="Stands"/>).
/// <para>The region is created with the store, one granule long, and grows to the need without waiting for the device.
/// A mapped region (<see cref="GpuRegion.Mapped"/>) backs and gives back a chunk at a time wherever its placements lie
/// (<see cref="Cover"/>); any other grows by a replacement the next recorded copy carries. It never grows past its limit,
/// which the selector's one region grant reserves (<see cref="SdfResidencyGrant.ReserveGrowth"/>): a mesh the arena finds
/// no room for under it is refused, its draws stay absent like an owed mesh's, and the bakes coarsen what the views can
/// spare until the names fit.</para>
/// <para>Invariants, and the one place each is enforced:</para>
/// <para>A mesh stands (<see cref="Stands"/>) only once every word of it at its current placement has been written by a
/// completed submission (<c>CompleteLanding</c>, on the fence the landing job's service observed) or by a move the
/// region owes, which every upload records before its residency's passes (<see cref="RecordOwed"/>). The owed set's one
/// door is <c>OwedMeshes</c>.</para>
/// <para>The words a moved mesh left stay allocated and backed until the move's copy is recorded and a residency has
/// uploaded twice since (<c>ReleaseMoveSources</c>): a look entry a residency staged before the move reads them until
/// that residency stages again, and every residency whose entries name a mesh whose address or standing changed is told
/// to stage those entries again before it next draws (<see cref="SdfWorldTables.NoteStoreChange"/>). The guarantee stops
/// at a residency that draws a held frame without staging: the tables' two staging doors read the note, and nothing
/// else draws.</para>
/// <para>Thread-safe: every member takes the store's gate, which a residency's staging holds across its names and its
/// plan, so two residencies staged side by side never interleave a plan with a read of it.</para>
/// </summary>
public sealed partial class SdfMeshRegionStore : IDisposable {
    /// <summary>The most bytes the region can hold on any device, a whole number of words
    /// (<see cref="GpuRegion.MaxByteCount"/>): the arena's address range. The limit the grant reserves for the region is
    /// held to what the region holds on its own device (<see cref="GpuRegion.MostBytes"/>), which may be less.</summary>
    public const ulong MostBytes = ((ulong)GpuRegion.MaxByteCount);
    /// <summary>The unit a region that grows by replacement is rounded up to: 16 MiB. A mapped region rounds to its chunk
    /// instead.</summary>
    public const ulong GranuleBytes = (16UL << 20);

    // The region's slots: the first for the landing jobs in flight, the rest for the copies an upload records.
    private const int LandingSlots = 4;
    private const int UploadSlots = 4;

    /// <summary>Gets the descriptor pools a store creates with its region: the region's own copy pool and its moves' and
    /// gathers' pools, over the landing and upload slots.</summary>
    public static GpuDescriptorPoolSizes[] DescriptorPools => GpuRegion.OwnedPoolSizes(slotCount: (LandingSlots + UploadSlots), runCopies: true);

    private readonly Lock m_gate = new();
    private readonly IGpuDeviceContext m_device;
    private readonly IGpuComputePipeline m_copyPipeline;
    private readonly SdfResidencyGrant m_grant;
    private readonly Staging m_staging;
    private readonly MemoryAccount.Owner m_hostCopies = MemoryAccount.Shared.CreateOwner(name: "sdf.mesh-region.host-copies");
    private readonly SdfMeshRegionArena m_arena;
    private readonly GpuRegion m_region;
    private readonly MemoryAccount.DeviceReservation? m_packingHold;
    private readonly GpuPageWorkspace? m_workspace;
    private bool m_packing;
    private GpuPagePacking m_pageState;
    private long m_packedPages;
    private readonly GpuRetirementQueue<IDisposable> m_retired = new();
    private readonly List<SdfWorldTables> m_clients = [];
    // Each named mesh's residencies, with how many look entries of each name it.
    private readonly Dictionary<SdfMesh, Use> m_uses = new(comparer: ReferenceEqualityComparer.Instance);
    // Each placed mesh's words in the region, as a draw record names them: the arena's placements, kept beside them.
    private readonly Dictionary<SdfMesh, SdfMeshRegionMesh> m_placements = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SdfMesh, GpuBufferPages.Lease> m_pages = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly CodeDerivedTable<object, ProbeProof> m_probeProofs = new();
    private readonly Stack<int> m_freeLandingSlots = new();
    private readonly Stack<int> m_freeUploadSlots = new();
    private readonly HashSet<SdfMesh> m_standing = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly List<SdfMesh> m_scratch = [];

    private IGpuBuffer? m_pageDestination;
    private ulong m_pageRevision;
    private long m_version;
    private bool m_disposed;
    private bool m_trimListening;
    // One while an account trim request waits: it is raised on whichever thread asked, and served under the gate at the
    // next residency's service.
    private int m_trimRequested;
    // Whether a plan forgot or moved meshes since the region was last fitted to the arena.
    private bool m_fitOwed;
    // The copies an upload recorded that its residency has not submitted yet, and those submitted and not yet complete.
    private int m_unsubmitted;
    // The residencies that uploaded since the latest moves were recorded: a second upload by any of them releases the
    // words the moves left.
    private readonly HashSet<SdfWorldTables> m_moveWitnesses = new(comparer: ReferenceEqualityComparer.Instance);
    private long m_bytes;
    private long m_moved;
    private long m_gpuMoves;
    private long m_gpuMovedWords;
    private long m_refusals;
    private long m_forgotten;
    private long m_moveSlotMisses;
    private long m_wordsWritten;

    // Only a successful check is kept. A landing can make a failed check succeed without changing placement.
    private sealed class ProbeProof {
        public IGpuBuffer? Buffer;
        public long Bytes;
        public ulong PageRevision;
        public long PlacementVersion;
    }

    // One named mesh's residencies, each with how many of its look entries name the mesh, the priority it last measured
    // for it from the rows naming those entries (SdfWorldTables.MeasureLanding) with the first row at it, and the measure
    // epoch it was measured in (zero before its first measure). A residency's entries, rows and draws are its own, packed
    // on whichever thread packs it, so only that residency's staging measures them (MeasureUse), and the store ranks a
    // mesh by what each residency last told it. A mesh few residencies name is the rule, so the lists stay arrays walked
    // in order.
    private sealed class Use {
        public SdfWorldTables[] Clients = new SdfWorldTables[2];
        public (int Count, int Floors)[] Names = new (int, int)[2];
        public float[] Priority = new float[2];
        public int[] First = new int[2];
        public long[] Measured = new long[2];
        public int Count;

        public int IndexOf(SdfWorldTables client) {
            for (var index = 0; (index < Count); index++) { if (ReferenceEquals(objA: Clients[index], objB: client)) { return index; } }
            return -1;
        }
    }

    internal SdfMeshRegionStore(IGpuDeviceContext device, IGpuComputePipeline copyPipeline, SdfResidencySelector selector) {
        m_device = device;
        m_copyPipeline = copyPipeline;
        // The arena places nothing past the region's first granule until the grant reserves room to grow (PrepareLimit).
        m_arena = new SdfMeshRegionArena(limitBytes: GranuleBytes);
        m_owed = new OwedMeshes(arena: m_arena, touched: m_landingTouched);

        var services = device.Services;
        var first = ((services.BufferFactory.MappedChunkBytes is var chunk and > 0UL) ? ((long)chunk) : ((long)GranuleBytes));

        // Reserved before the region is created, so the ledger admits its first buffer against the grant.
        m_grant = selector.RegisterRegion();
        m_grant.Created(capacityBytes: first);
        m_staging = new Staging(selector.ReserveStaging());
        try {
            m_region = new GpuRegion(
                bindings: services.Bindings,
                buffers: services.BufferFactory,
                byteCount: first,
                copyPipeline: copyPipeline,
                memory: GpuHostVisibleMemory.Host,
                name: new GpuObjectName(owner: m_grant.RegionPayer, part: "mesh-region"),
                policy: GpuResidencyPolicy.Staged,
                recorder: services.Recorder,
                slotCount: (LandingSlots + UploadSlots),
                hostCopies: m_hostCopies,
                staging: new GpuObjectName(owner: SdfResidencySelector.RegionStagingOwner, part: "mesh-region"),
                // The raster passes' indexed draws read their indices from the region in place (SdfMeshOcclusion.RecordDraws),
                // and the probe scene's bottom levels their triangles (SdfMeshProbeGpuWork.Rays).
                destinationUsage: (GpuBufferUsage.Index | ((device.Capabilities?.Has(required: GpuOptionalCapabilities.RayQuery) ?? false) ? GpuBufferUsage.AccelerationStructureInput : GpuBufferUsage.None)),
                // Grows and shrinks in place where the device can back a buffer a chunk at a time, so a growth never holds
                // two regions at once (SdfResidencySelector leaves no replacement's room for it).
                mapped: true,
                // Every word lands through a gather or a move, so the region keeps no copy of them on the host.
                hostCopyBytes: 0L
            ) { StagingGrowth = m_staging };
            m_region.ReserveRunCopies();
            if (m_region.Mapped) {
                m_packingHold = selector.ReservePacking();
                // Scratch is optional and created at boot. A trim never attempts
                // to create it, even if the original admission was deferred.
                if (m_packingHold.TryReserve(m_region.MappedChunkBytes)) {
                    try {
                        m_workspace = new GpuPageWorkspace(services, (ulong)m_region.MappedChunkBytes, m_packingHold.Owner);
                    } catch (GpuMemoryRefusedException) {
                        _ = m_packingHold.TryReserve(0);
                    }
                }
            }
        } catch {
            m_workspace?.Dispose();
            m_packingHold?.Dispose();
            m_region?.Dispose();
            m_staging.Dispose();
            m_grant.Dispose();
            m_hostCopies.Dispose();
            throw;
        }
        m_region.Shadow(shadowBytes: 0L, source: new NoWords());
        m_grant.Mapped = m_region.Mapped;
        m_grant.Created(capacityBytes: ((long)m_region.DestinationBytes));
        // The arena compacts by moving standing meshes on the GPU (SdfMeshRegionArena.Moved, GpuRegion.TryOweMove). A
        // mapped region's free words cost nothing past the chunks they share, so only an unmapped one compacts to shrink.
        m_arena.TrackChunks(m_region.MappedChunkBytes / sizeof(uint));
        m_bytes = m_region.ByteCount;
        for (var slot = (LandingSlots - 1); (slot >= 0); slot--) { m_freeLandingSlots.Push(item: slot); }
        for (var slot = ((LandingSlots + UploadSlots) - 1); (slot >= LandingSlots); slot--) { m_freeUploadSlots.Push(item: slot); }
    }

    // The region stages no word from the host: a flush that asks for one finds zeros, which no draw reads.
    private sealed class NoWords : IGpuRegionSource {
        private static readonly uint[] Zeros = new uint[(1 << 12)];

        public void WriteWords(IGpuStorageBuffer buffer, ulong destinationOffsetBytes, int word, int count) {
            while (count > 0) {
                var piece = Math.Min(val1: count, val2: Zeros.Length);

                buffer.Write<uint>(data: Zeros.AsSpan(length: piece, start: 0), destinationOffsetBytes: destinationOffsetBytes);
                destinationOffsetBytes += (((ulong)piece) * sizeof(uint));
                count -= piece;
            }
        }
    }

    /// <summary>Gets the gate every member takes, which a residency's staging holds across its names, its plan and the
    /// records it packs from the plan's placements.</summary>
    internal Lock Gate => m_gate;
    /// <summary>Gets the region-copy pipeline the region records with.</summary>
    internal IGpuComputePipeline CopyPipeline => m_copyPipeline;
    /// <summary>Gets the region's destination buffer, which every residency's sets bind at the mesh region's member. A
    /// region that grows by replacement answers another buffer once it has grown (<see cref="BufferGeneration"/>).</summary>
    internal IGpuBuffer Buffer { get { lock (m_gate) { return m_region.Buffer(slot: 0); } } }
    /// <summary>Gets a count that moves whenever <see cref="Buffer"/> answers another buffer, so a residency writes its
    /// sets again.</summary>
    internal long BufferGeneration { get; private set; }
    /// <summary>Gets a count that moves whenever a placement is given, moved or taken back.</summary>
    internal long Version => Volatile.Read(location: ref m_version);
    /// <summary>Gets the region's grant from the selector: the reservation the region grows under.</summary>
    public SdfResidencyGrant Grant => m_grant;
    /// <summary>Gets the bytes the region holds. Safe to read from any thread.</summary>
    public long Bytes => Volatile.Read(location: ref m_bytes);
    /// <summary>Gets the bytes of the region the placed meshes use: up to the last placed mesh.</summary>
    public long UsedBytes { get { lock (m_gate) { return (m_arena.Words * sizeof(uint)); } } }
    /// <summary>Gets the most bytes the region places, as its grant last reserved them before a plan.</summary>
    public long LimitBytes { get { lock (m_gate) { return (m_arena.LimitWords * sizeof(uint)); } } }
    /// <summary>Gets whether the store was disposed: its last residency left.</summary>
    internal bool IsDisposed => m_disposed;
    /// <summary>Gets how many residencies are attached.</summary>
    public int Clients { get { lock (m_gate) { return m_clients.Count; } } }

    // Adds a residency; false for a store its last residency already left, which is disposed.
    internal bool TryAttach(SdfWorldTables client) {
        lock (m_gate) {
            if (m_disposed) { return false; }
            m_clients.Add(item: client);
            if (!m_trimListening) { MemoryAccount.Shared.TrimRequested += RequestTrim; m_trimListening = true; }

            return true;
        }
    }
    // Takes a residency out: its rows' names and its names ahead go, and the last residency to leave disposes the store.
    // The caller disposes its tables only once no submission reads them, the region among them.
    internal void Detach(SdfWorldTables client, List<(SdfMesh Mesh, bool Product)> ahead) {
        lock (m_gate) {
            if (m_disposed || !m_clients.Remove(item: client)) { return; }
            PruneExchanges(client, ahead: null);
            m_scratch.Clear();
            foreach (var (mesh, use) in m_uses) { if (use.IndexOf(client: client) >= 0) { m_scratch.Add(item: mesh); } }
            // Each mesh's own count goes, one name at a time: a mesh a renumbered one draws its geometry from is listed
            // itself, with the names those meshes' rows gave it, so nothing here follows a mesh to its source.
            foreach (var mesh in m_scratch) {
                var use = m_uses[mesh];

                var names = use.Names[use.IndexOf(client)];
                for (var i = 0; i < names.Count; i++) { UnnameOne(client, mesh, floor: i < names.Floors); }
            }
            m_scratch.Clear();
            _ = m_unmeasured.RemoveAll(match: entry => ReferenceEquals(objA: entry.Client, objB: client));
            foreach (var (mesh, product) in ahead) { m_arena.UnnameAhead(mesh: mesh, product: product); }
            ahead.Clear();
            _ = m_moveWitnesses.Remove(item: client);
            m_landingAheadStale = true;
            m_owed.Sync();
            if (m_clients.Count == 0) { Dispose(); }
        }
    }

    private void RequestTrim() {
        if (Interlocked.Exchange(location1: ref m_trimRequested, value: 1) == 0) { MemoryAccount.Shared.DeferTrim(); }
    }

    /// <summary>Names a mesh for one more look entry of a residency.</summary>
    /// <param name="client">The residency's tables.</param>
    /// <param name="mesh">The mesh, a chunk of a chunked mesh being a mesh of its own.</param>
    /// <param name="floor">The entry has no cheaper display fallback.</param>
    internal void Name(SdfWorldTables client, SdfMesh mesh, bool floor) {
        lock (m_gate) {
            NameOne(client, mesh, floor);
            // A mesh renumbered from another draws that mesh's geometry, so an entry naming it names both.
            if (mesh.GeometrySource is { } source) { NameOne(client, source, floor); }
        }
    }
    // The meshes renumbered from each mesh that an entry names (SdfMesh.GeometrySource): what a change to the mesh's place
    // or standing reaches beside the mesh itself, since their draws read its words.
    private readonly Dictionary<SdfMesh, List<SdfMesh>> m_variants = new(comparer: ReferenceEqualityComparer.Instance);

    private void NameOne(SdfWorldTables client, SdfMesh mesh, bool floor) {
        {
            if (!m_uses.TryGetValue(key: mesh, value: out var use)) {
                m_uses.Add(key: mesh, value: use = new Use());
                if (mesh.GeometrySource is { } source) {
                    if (!m_variants.TryGetValue(key: source, value: out var variants)) { m_variants.Add(key: source, value: variants = []); }
                    variants.Add(item: mesh);
                }
                Recompose(mesh: mesh);
            }

            var index = use.IndexOf(client: client);

            if (index < 0) {
                var words = SdfMeshRegion.PlacedWordsOf(mesh: mesh);

                // The mesh's words are shared out among the residencies that name it, so the residencies' named bytes
                // together are the bytes the names hold.
                for (var other = 0; (other < use.Count); other++) { use.Clients[other].AttributeNamedWords(delta: ((((double)words) / (use.Count + 1)) - (((double)words) / use.Count))); }
                if (use.Count == use.Clients.Length) {
                    Array.Resize(array: ref use.Clients, newSize: (2 * use.Count)); Array.Resize(array: ref use.Names, newSize: (2 * use.Count));
                    Array.Resize(array: ref use.Priority, newSize: (2 * use.Count)); Array.Resize(array: ref use.First, newSize: (2 * use.Count));
                    Array.Resize(array: ref use.Measured, newSize: (2 * use.Count));
                }
                index = use.Count++;
                use.Clients[index] = client;
                use.Names[index] = default;
                use.Priority[index] = float.NegativeInfinity;
                use.First[index] = -1;
                use.Measured[index] = 0L;
                // The staging naming it measures it before its plan ranks anything (Plan), so no use is ranked unmeasured.
                m_unmeasured.Add(item: (mesh, client));
                client.AttributeNamedWords(delta: (((double)words) / use.Count));
                if (m_landingRanks.ContainsKey(key: mesh)) { client.AddOwedWords(delta: words); }
            }
            use.Names[index].Count++;
            if (floor) { use.Names[index].Floors++; }
            m_arena.Name(mesh, floor);
            m_landingTouched.Add(item: mesh);
        }
    }
    /// <summary>Lets go of one look entry's name of a mesh.</summary>
    /// <param name="client">The residency's tables.</param>
    /// <param name="mesh">The mesh.</param>
    /// <param name="floor">The entry was named without a cheaper display fallback.</param>
    internal void Unname(SdfWorldTables client, SdfMesh mesh, bool floor) {
        lock (m_gate) {
            UnnameOne(client, mesh, floor);
            if (mesh.GeometrySource is { } source) { UnnameOne(client, source, floor); }
        }
    }
    private void UnnameOne(SdfWorldTables client, SdfMesh mesh, bool floor) {
        {
            var use = m_uses[mesh];
            var index = use.IndexOf(client: client);

            m_arena.Unname(mesh, floor);
            m_landingTouched.Add(item: mesh);
            if (floor) { use.Names[index].Floors--; }
            if (--use.Names[index].Count > 0) { return; }

            var words = SdfMeshRegion.PlacedWordsOf(mesh: mesh);

            client.AttributeNamedWords(delta: -(((double)words) / use.Count));
            if (m_landingRanks.ContainsKey(key: mesh)) { client.AddOwedWords(delta: -words); }
            use.Count--;
            use.Clients[index] = use.Clients[use.Count];
            use.Names[index] = use.Names[use.Count];
            use.Priority[index] = use.Priority[use.Count];
            use.First[index] = use.First[use.Count];
            use.Measured[index] = use.Measured[use.Count];
            use.Clients[use.Count] = null!;
            if (use.Count == 0) {
                _ = m_uses.Remove(key: mesh);
                if ((mesh.GeometrySource is { } source) && m_variants.TryGetValue(key: source, value: out var variants) && variants.Remove(item: mesh) && (variants.Count == 0)) { _ = m_variants.Remove(key: source); }
                return;
            }
            for (var other = 0; (other < use.Count); other++) { use.Clients[other].AttributeNamedWords(delta: ((((double)words) / use.Count) - (((double)words) / (use.Count + 1)))); }
        }
    }
    /// <summary>Names the meshes a residency's draws are about to name, in place of those it named ahead before: each is
    /// placed beside the meshes the draws read and lands after the meshes a draw waits on, and the store keeps it until a
    /// draw names it or it leaves every residency's set. No draw record changes.</summary>
    /// <param name="client">The residency's tables.</param>
    /// <param name="held">The names the residency holds ahead, which this call replaces with the new ones.</param>
    /// <param name="meshes">The meshes; one listed twice is named once.</param>
    /// <param name="products">How many of <paramref name="meshes"/>, from the first, replace a drawn mesh and wait
    /// beside it: the ones the region gives back first when its share of the pool falls. The rest keep their words.</param>
    internal void ReplaceAhead(SdfWorldTables client, List<(SdfMesh Mesh, bool Product)> held, IReadOnlyList<SdfMesh> meshes, int products) {
        lock (m_gate) {
            if (m_disposed) { return; }
            m_standing.Clear();
            m_scratch.Clear();
            // A mesh listed as a floor too is named as a floor: it keeps its words whatever else names it.
            // A mesh renumbered from another is named with the mesh whose geometry it draws.
            for (var index = products; (index < meshes.Count); index++) {
                if (m_standing.Add(item: meshes[index])) { m_scratch.Add(item: meshes[index]); }
                if ((meshes[index].GeometrySource is { } source) && m_standing.Add(item: source)) { m_scratch.Add(item: source); }
            }

            var floors = m_scratch.Count;

            for (var index = 0; (index < products); index++) {
                if (m_standing.Add(item: meshes[index])) { m_scratch.Add(item: meshes[index]); }
                if ((meshes[index].GeometrySource is { } source) && m_standing.Add(item: source)) { m_scratch.Add(item: source); }
            }
            // The new names are taken before the old ones go, so a mesh named both before and after keeps its name.
            for (var index = 0; (index < m_scratch.Count); index++) { m_arena.NameAhead(mesh: m_scratch[index], product: (index >= floors)); }
            foreach (var (mesh, product) in held) { m_arena.UnnameAhead(mesh: mesh, product: product); }
            held.Clear();
            for (var index = 0; (index < m_scratch.Count); index++) { held.Add(item: (m_scratch[index], (index >= floors))); }
            PruneExchanges(client, held);
            m_standing.Clear();
            m_scratch.Clear();
            Plan(planner: client);
            // A mesh that left the set unnamed lets its need go, and one named again takes it back and its place in line.
            m_owed.Sync();
            m_landingAheadStale = true;
        }
    }

    /// <summary>Places what the names ask and brings the region and every residency to the result: the region grows,
    /// backs and gives back what the placements cover, a newly placed mesh is owed, a moved mesh is copied on the GPU or
    /// owed again, and every residency whose rows name a moved mesh is told to stage those rows again. A residency
    /// other than the planner is also told when a mesh loses its place.</summary>
    /// <param name="planner">The residency whose staging asked for the plan.</param>
    /// <param name="measures">Whether the plan runs inside the planner's own staging of its rows, after it named them:
    /// the one place their priority may be measured (<see cref="SdfWorldTables.MeasureLanding"/>). Such a plan first
    /// measures every mesh the staging newly named, so every mesh a plan ranks carries a measure from each residency
    /// naming it, and measures the planner's own rows again for the meshes it ranks; any other plan ranks by what each
    /// residency last measured.</param>
    internal void Plan(SdfWorldTables? planner, bool measures = false) {
        Span<long> marks = stackalloc long[PlanSteps.Length + 1];
        var measured = 0;

        lock (m_gate) {
            if (m_disposed) { return; }
            marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
            // Invariant: a plan owes an upload-carried copy (a compaction's moves, a grown or replaced region's carry)
            // only while a slot is free to carry it, so the first upload to open records it (RecordOwed) before any
            // pass reads the words it moves; one free slot carries every copy the frame's plans owe, in one flush. A plan
            // runs on a pack worker, which polls no retirement, so it reads the slots the frame thread's service and the
            // uploads left. With none free it moves nothing, and the region neither grows nor shrinks: its meshes wait a
            // plan.
            m_mayOweCopies = (m_freeUploadSlots.Count > 0);
            PrepareLimit();
            m_measurer = null;
            measured = ((measures && (planner is not null)) ? BeginMeasures(planner: planner) : 0);
            marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
            try {
                m_arena.Plan(mayMove: m_mayOweCopies, priorityOf: (m_priorityOf ??= PriorityOf));
            } finally {
                // The epoch stays the planner's for the rest of its staging (RankLanding reads it); only this plan's
                // ranks measure through m_measurer.
                m_measurer = null;
            }
            marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
            Apply(planner: planner);
            m_grant.RegionNamed(bytes: NamedBytes);
            m_grant.Floor(m_arena.FloorWords * sizeof(uint));
            marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        LongSteps.Note(marks: marks, steps: PlanSteps, source: "Puck.SdfVm", tag: "[sdf.pack] long plan", countName: "rows-measured", count: measured);
    }
    // The parts of a plan its diagnostic line names: the limit and the staging's new measures, the arena's placing (each
    // placed mesh's priority measured), and applying the placements to the region and the residencies.
    private static readonly string[] PlanSteps = ["measure", "place", "apply"];
    // Whether the plan in progress may owe an upload-carried copy (Plan's invariant).
    private bool m_mayOweCopies = true;
    // The residency whose own staging runs the plan in progress, or null; the epoch the latest measuring plan began,
    // which every measure in that staging is stamped with; the residencies' uses named since their staging last
    // measured; and the arena's rank of a mesh, made once.
    private SdfWorldTables? m_measurer;
    private long m_measureEpoch;
    private readonly List<(SdfMesh Mesh, SdfWorldTables Client)> m_unmeasured = [];
    private Func<SdfMesh, float>? m_priorityOf;

    // Opens a measure epoch for a residency's staging and measures every use its names created since its last one.
    // Invariant: no use is ranked unmeasured. A use is created only by NameOne, which only a residency's staging reaches
    // (SdfWorldTables.StageMeshRegion), and that staging holds the gate from its names through this, its plan's first
    // step, so no plan in between can rank the use. A use another residency created stays listed until that residency's
    // staging measures it.
    private int BeginMeasures(SdfWorldTables planner) {
        m_measureEpoch++;
        m_measurer = planner;

        var kept = 0;
        var rows = 0;

        for (var index = 0; (index < m_unmeasured.Count); index++) {
            var (mesh, client) = m_unmeasured[index];

            if (!ReferenceEquals(objA: client, objB: planner)) { m_unmeasured[kept++] = m_unmeasured[index]; continue; }
            if (m_uses.TryGetValue(key: mesh, value: out var use)) { rows += MeasureUse(best: out _, client: planner, first: out _, mesh: mesh, use: use); }
        }
        m_unmeasured.RemoveRange(count: (m_unmeasured.Count - kept), index: kept);
        return rows;
    }
    // A named mesh's priority among those a plan places (MeasureUse): the planning residency measures its own rows now
    // where the plan runs in its staging. Under the gate, inside a plan.
    private float PriorityOf(SdfMesh mesh) {
        if (!m_uses.TryGetValue(key: mesh, value: out var use)) { return 0f; }
        _ = MeasureUse(best: out var best, client: m_measurer, first: out _, mesh: mesh, use: use);
        return best;
    }
    // The one measure of a named mesh's priority, which both the arena's placing order and the landing order rank by
    // (SdfMeshPriorityOrder): a residency in its staging (client) measures its own rows naming an entry of the mesh, at most once a
    // measure epoch, and the mesh takes the highest priority any residency naming it last measured, with the first row at
    // it; zero, a row with no demand point's priority, and no row where none was measured. The rows measured.
    private int MeasureUse(SdfMesh mesh, Use use, SdfWorldTables? client, out float best, out int first) {
        var rows = 0;

        if ((client is not null) && (use.IndexOf(client: client) is var own and >= 0) && (use.Measured[own] != m_measureEpoch)) {
            var priority = float.NegativeInfinity;
            var row = -1;

            rows = client.MeasureLanding(best: ref priority, first: ref row, mesh: mesh);
            use.Priority[own] = priority;
            use.First[own] = row;
            use.Measured[own] = m_measureEpoch;
        }
        best = float.NegativeInfinity;
        first = -1;
        for (var index = 0; (index < use.Count); index++) {
            if ((first < 0) || (use.Priority[index] > best)) { best = use.Priority[index]; first = use.First[index]; }
        }
        if (float.IsNegativeInfinity(f: best)) { best = 0f; }
        return rows;
    }
    // The bytes of every mesh the draws name that the arena holds a name for: the store's one reading, which the selector
    // budgets by (SdfResidencyGrant.RegionNamed) and the store's line prints. A residency's own share of it is the tables'
    // (SdfWorldTables.MeshRegionNamedBytes), which `world.residency` prints as `region-named`.
    private long NamedBytes => (m_arena.NamedWords * sizeof(uint));

    // Only a last name can return physical bytes. A floor or another client can still need
    // the same geometry when this observer's fine rows have all gone unused.
    internal long ReclaimableBytes(SdfWorldTables client, HashSet<SdfMesh> detail) {
        long bytes = 0;
        lock (Gate) {
            foreach (var piece in detail) {
                if (m_uses.TryGetValue(piece, out var use) && use.Count == 1 && use.Clients[0] == client &&
                    use.Names[0].Floors == 0 && StandsOne(piece)) {
                    bytes += (long)SdfMeshRegion.PlacedWordsOf(piece) * sizeof(uint);
                }
            }
        }
        return bytes;
    }
    // Brings the store's own state to the arena's latest plan, clip or trim.
    private void Apply(SdfWorldTables? planner) {
        Span<long> marks = stackalloc long[ApplySteps.Length + 1];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (m_arena.Changed) { m_version++; }
        ForgetArenaMeshes(except: null);
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        // A fit waits for the copies of moved meshes, which read words past the arena's end until they run. An arena the
        // plan emptied fits too, to the least region, so a region whose meshes all left gives its buffer back. A
        // forgetting owes a fit wherever it ran (ForgetArenaMeshes).
        m_fitOwed |= (m_arena.Moved.Count > 0);
        if (m_fitOwed && !m_arena.HoldsMoveSources && m_mayOweCopies) {
            m_fitOwed = false;
            Fit(bytes: (((ulong)m_arena.Words) * sizeof(uint)));
        }
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (m_arena.Words > 0L) {
            EnsureCapacity(bytes: (((ulong)m_arena.Words) * sizeof(uint)), planner: planner);
            marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
            Cover();
        } else {
            marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
            m_grant.Kept();
        }
        marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var mesh in m_arena.Placed) {
            if (!m_arena.Placements.TryGetValue(key: mesh, value: out var word)) { continue; }
            // A mesh placed again within one plan held another place until now: nothing of it stands at this one.
            ForgetLanding(mesh: mesh);
            _ = m_pages.Remove(key: mesh);
            Recompose(mesh: mesh);
            m_owed.Add(mesh: mesh);
        }
        // Whether each moved mesh stood at the words it left is read before it is settled.
        m_standing.Clear();
        foreach (var mesh in m_arena.Moved) {
            if (!m_owed.Contains(mesh: mesh) && m_pages.TryGetValue(key: mesh, value: out var stood) && stood.IsCurrent) { _ = m_standing.Add(item: mesh); }
        }
        foreach (var mesh in m_arena.Moved) {
            MoveMesh(mesh: mesh, stood: m_standing.Contains(item: mesh));
            Notify(mesh: mesh);
        }
        if (m_arena.Moved.Count > 0) { m_moveWitnesses.Clear(); }
        m_standing.Clear();
        marks[5] = System.Diagnostics.Stopwatch.GetTimestamp();
        RefreshPages();
        marks[6] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (m_arena.Changed) {
            m_refusals += m_arena.Refused.Count;
            // An owed mesh the names let go of lets its need go, and one named again takes it back.
            m_owed.Sync();
        }
        marks[7] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: ApplySteps, source: "Puck.SdfVm", tag: "[sdf.pack] long apply", countName: "placed", count: m_arena.Placed.Count);
    }
    // The parts of applying a plan its diagnostic line names: forgetting what left, fitting the region, growing it,
    // covering the placements with backing, owing and moving the placed meshes, refreshing the pages and syncing the
    // owed set.
    private static readonly string[] ApplySteps = ["forget", "fit", "grow", "cover", "meshes", "pages", "sync"];
    // A placement of a mesh's words from a first word: its vertex section, triangle materials, indices and skin, in that
    // order.
    private static SdfMeshRegionMesh PlacementAt(SdfMesh mesh, int vertexWord) {
        var materialWord = (vertexWord + SdfMeshRegion.VertexWordsOf(mesh: mesh));
        var indexWord = (materialWord + SdfMeshRegion.MaterialWordsOf(mesh: mesh));
        var skinWord = (mesh.VertexMembers.IsEmpty ? 0 : (indexWord + SdfMeshRegion.IndexWordsOf(mesh: mesh)));

        return new SdfMeshRegionMesh(IndexCount: mesh.IndexCount, IndexWord: indexWord, MaterialWord: materialWord, VertexWord: vertexWord, SkinWord: skinWord);
    }
    // Tells residencies whose entries name a mesh, or a mesh renumbered from it, that its address or standing changed.
    private void Notify(SdfMesh mesh, SdfWorldTables? except = null) {
        NotifyOne(except: except, mesh: mesh);
        if (!m_variants.TryGetValue(key: mesh, value: out var variants)) { return; }
        foreach (var variant in variants) { NotifyOne(except: except, mesh: variant); }
    }
    private void NotifyOne(SdfMesh mesh, SdfWorldTables? except) {
        if (!m_uses.TryGetValue(key: mesh, value: out var use)) { return; }
        for (var index = 0; (index < use.Count); index++) {
            if (!ReferenceEquals(objA: use.Clients[index], objB: except)) { use.Clients[index].NoteStoreChange(mesh: mesh); }
        }
    }
    // Brings a mesh's placement, and those of the meshes renumbered from it, to the arena's: a mesh that owns its
    // geometry lies whole from its first word, and one renumbered from another holds its triangle materials at its own
    // word and draws its vertices, indices and members from the other's.
    private void Recompose(SdfMesh mesh) {
        RecomposeOne(mesh: mesh);
        if (!m_variants.TryGetValue(key: mesh, value: out var variants)) { return; }
        foreach (var variant in variants) { RecomposeOne(mesh: variant); }
    }
    private void RecomposeOne(SdfMesh mesh) {
        if (!m_arena.Placements.TryGetValue(key: mesh, value: out var word)) { _ = m_placements.Remove(key: mesh); return; }
        if (mesh.GeometrySource is not { } source) { m_placements[mesh] = PlacementAt(mesh: mesh, vertexWord: word); return; }
        if (!m_arena.Placements.TryGetValue(key: source, value: out var sourceWord)) { _ = m_placements.Remove(key: mesh); return; }

        var body = PlacementAt(mesh: source, vertexWord: sourceWord);

        m_placements[mesh] = new SdfMeshRegionMesh(IndexCount: mesh.IndexCount, IndexWord: body.IndexWord, MaterialWord: word, VertexWord: body.VertexWord, SkinWord: body.SkinWord);
    }
    // Whether a mesh's own words stand at its place.
    private bool StandsOne(SdfMesh mesh) => (m_arena.Placements.ContainsKey(key: mesh) && !m_owed.Contains(mesh: mesh) && m_pages.TryGetValue(key: mesh, value: out var pages) && pages.IsCurrent);
    // The arena took these meshes' placements back: their words are free for the next mesh they hold, so they owe none,
    // their landing starts again should a plan place them later, and a residency whose entries name one stages them
    // absent: the planning residency too, whose staging appends the entries the store changed after its plan. Only a
    // committed exchange spares its client (`except`), whose next published entries replace the ones naming what it
    // released. Every forgetting (a plan's, a cap's, a trim's, a clip's) owes the region a fit at the next plan, since that
    // plan starts the arena's lists afresh and would not see what left before it.
    private void ForgetArenaMeshes(SdfWorldTables? except) {
        m_fitOwed |= (m_arena.Forgotten.Count > 0);
        foreach (var mesh in m_arena.Forgotten) {
            if (m_arena.Placements.ContainsKey(key: mesh)) { continue; }
            if (!m_pages.ContainsKey(key: mesh) && !m_owed.Contains(mesh: mesh) && !m_placements.ContainsKey(key: mesh)) { continue; }
            m_forgotten++;
            ForgetLanding(mesh: mesh);
            var stood = (m_pages.Remove(key: mesh) && !m_owed.Contains(mesh: mesh));

            _ = m_owed.Remove(mesh: mesh);
            Recompose(mesh: mesh);
            if (stood) { Notify(mesh: mesh, except: except); }
        }
    }
    // Mapping changes invalidate publication even when no name changed. Re-owe only the affected meshes, which land
    // again through the ordinary door, and tell the residencies whose rows read them.
    private void RefreshPages() {
        var destination = m_region.Buffer(slot: 0);
        var revision = m_region.PageRevision;

        if (ReferenceEquals(objA: destination, objB: m_pageDestination) && (revision == m_pageRevision)) { return; }
        if (!ReferenceEquals(objA: destination, objB: m_pageDestination) && (m_pageDestination is not null)) {
            BufferGeneration++;
            foreach (var client in m_clients) { client.NoteStoreBuffer(); }
        }
        m_pageDestination = destination;
        m_pageRevision = revision;
        m_scratch.Clear();
        foreach (var (mesh, lease) in m_pages) { if (!lease.IsCurrent) { m_scratch.Add(item: mesh); } }
        foreach (var mesh in m_scratch) {
            _ = m_pages.Remove(key: mesh);
            m_owed.Add(mesh: mesh);
            ForgetLanding(mesh: mesh);
            Notify(mesh: mesh);
        }
        m_scratch.Clear();
    }
    // Settles a mesh the arena moved (SdfMeshRegionArena.Moved). One that stood at the words it left is copied from them
    // on the GPU (GpuRegion.TryOweMove), in the next recorded copy and before any word landed after it, so it stays
    // standing at its new words and no word of it passes through the host. Any other is owed and lands through the
    // background work, its rows absent until it has.
    private void MoveMesh(SdfMesh mesh, bool stood) {
        m_moved++;
        ForgetLanding(mesh: mesh);
        _ = m_pages.Remove(key: mesh);
        Recompose(mesh: mesh);
        if (!m_arena.Placements.TryGetValue(key: mesh, value: out var word)) {
            _ = m_owed.Remove(mesh: mesh);
            return;
        }

        var words = SdfMeshRegion.PlacedWordsOf(mesh: mesh);

        if (stood && (m_region.TryLease((((long)word) * sizeof(uint)), (((long)words) * sizeof(uint))) is { } lease) &&
            m_arena.MovedFrom(mesh: mesh, word: out var from) && m_region.TryOweMove(
                destinationOffset: (((long)word) * sizeof(uint)),
                length: (((long)words) * sizeof(uint)),
                sourceOffset: (((long)from) * sizeof(uint)))) {
            m_pages[mesh] = lease;
            _ = m_owed.Remove(mesh: mesh);
            m_gpuMoves++;
            m_gpuMovedWords += words;
            return;
        }
        m_owed.Add(mesh: mesh);
    }

    /// <summary>Returns where a placed mesh's words lie in the region.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <param name="placement">The words, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="false"/> for a mesh the arena does not hold.</returns>
    internal bool TryPlacement(SdfMesh mesh, out SdfMeshRegionMesh placement) {
        lock (m_gate) { return m_placements.TryGetValue(key: mesh, value: out placement); }
    }
    /// <summary>Returns whether a mesh's words stand in the region where a draw naming it would read them: the arena
    /// holds it, the region owes none of its words, and its destination page generation still stands.</summary>
    /// <param name="mesh">The mesh, a chunk of a chunked mesh being a mesh of its own.</param>
    /// <returns><see langword="true"/> when a draw may name the mesh without waiting out of the frame.</returns>
    internal bool Stands(SdfMesh mesh) {
        lock (m_gate) { return StandsUnderGate(mesh: mesh); }
    }

    // The selected and unselected payload in this client's landed placements. Each placement is counted once,
    // including the geometry backing material variants. Other clients may share a placement.
    internal (long Selected, long Unselected, int UnselectedMeshes) SelectionBytes(Dictionary<SdfMesh, bool> placements) {
        lock (m_gate) {
            var selected = 0L;
            var unselected = 0L;
            var meshes = 0;
            foreach (var (mesh, used) in placements) {
                if (!StandsOne(mesh)) { continue; }
                var bytes = (long)SdfMeshRegion.PlacedWordsOf(mesh) * sizeof(uint);
                if (used) { selected += bytes; }
                else { unselected += bytes; meshes++; }
            }
            return (selected, unselected, meshes);
        }
    }

    private bool StandsUnderGate(SdfMesh mesh) => (StandsOne(mesh: mesh) && ((mesh.GeometrySource is not { } source) || StandsOne(mesh: source)));
    /// <summary>Returns whether the region still owes a named mesh's words: it is placed and has not landed, or a draw
    /// names it and the arena refuses it under its limit.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns><see langword="true"/> while the region owes it.</returns>
    internal bool Owes(SdfMesh mesh) {
        lock (m_gate) { return (OwesOne(mesh: mesh) || ((mesh.GeometrySource is { } source) && OwesOne(mesh: source))); }
    }
    private bool OwesOne(SdfMesh mesh) => (m_arena.Refused.Contains(item: mesh) || LandsOne(mesh: mesh));
    /// <summary>Returns whether a mesh is on its way into the region: it is placed and the region still owes its words, so
    /// it stands once its landing completes. A mesh the arena refuses, or holds no place for, is not.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns><see langword="true"/> while the mesh, or the mesh whose geometry it draws, is landing.</returns>
    internal bool Lands(SdfMesh mesh) {
        lock (m_gate) { return (LandsOne(mesh: mesh) || ((mesh.GeometrySource is { } source) && LandsOne(mesh: source))); }
    }
    private bool LandsOne(SdfMesh mesh) => m_arena.Placements.ContainsKey(mesh) && m_owed.Contains(mesh) && !m_owed.IsSetAside(mesh);
    /// <summary>Returns whether a draw names a mesh the region refuses: the arena found no room for it under its limit,
    /// its words could not be written (set aside), or the device refused memory for the chunk it was placed in. Its
    /// draws wait out of the frame until a later plan fits it. A chunk whose backing only waits for the provisioning
    /// thread refuses nothing: the mesh is still landing.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns><see langword="true"/> while the region refuses it.</returns>
    internal bool Refuses(SdfMesh mesh) {
        lock (m_gate) { return RefusesOne(mesh) || (mesh.GeometrySource is { } source && RefusesOne(source)); }
    }
    private bool RefusesOne(SdfMesh mesh) => m_arena.Refused.Contains(mesh) || m_owed.IsSetAside(mesh) || HasNoBacking(mesh) ||
        (HostLandingRequest > 0 && NeedsStaging(mesh));
    private bool NeedsStaging(SdfMesh mesh) => LandsOne(mesh) && mesh.Resident;
    // The minimum transfer the store could not stage for this mesh. A global shortage
    // alone says nothing about meshes refused a place in the arena.
    internal bool WaitsForStaging(SdfMesh mesh) {
        lock (m_gate) {
            return HostLandingRequest > 0 && (NeedsStaging(mesh) || (mesh.GeometrySource is { } source && NeedsStaging(source)));
        }
    }

    // Whether the latest fit was refused memory, not only deferred to the provisioning thread (m_backingDeferred).
    private bool MemoryRefused => m_backingRefused && !m_backingDeferred;
    private bool HasNoBacking(SdfMesh mesh) => MemoryRefused && m_arena.Placements.TryGetValue(mesh, out var word) &&
        !m_region.IsBacked(bytes: (long)SdfMeshRegion.PlacedWordsOf(mesh) * sizeof(uint), offset: (long)word * sizeof(uint));

    /// <summary>Returns whether the region found no room for a mesh named ahead beside the meshes the draws read: the
    /// arena placed it nowhere, or the device refused to back the words it was placed in (a mapped region's chunk).
    /// The bake can exchange it for an exclusive predecessor or settle at a coarser tier.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns><see langword="true"/> when the mesh is named ahead and refused.</returns>
    internal bool RefusesAhead(SdfMesh mesh) {
        lock (m_gate) { return (RefusesAheadOne(mesh: mesh) || ((mesh.GeometrySource is { } source) && RefusesAheadOne(mesh: source))); }
    }
    private bool RefusesAheadOne(SdfMesh mesh) => m_arena.AheadRefused.Contains(mesh) || RefusesOne(mesh);
    /// <summary>Gets whether any mesh may be refused now (<see cref="Refuses"/>), so a reader with nothing refused skips
    /// asking mesh by mesh.</summary>
    internal bool HasRefusals { get { lock (m_gate) { return m_arena.Refused.Count != 0 || m_owed.HasSetAside || MemoryRefused || HostLandingRequest > 0; } } }

    // Called only during a background admission on the frame thread. An owed geometry is never bound. `unplaced` tells a
    // refusal for the scene's own meshes (one the region does not place or whose words do not stand, which only a scene
    // that leaves the mesh out answers) from one for the region's copies in flight, which the next upload settles.
    internal bool TryProbeScene(SdfMeshIrradianceScene scene, out IReadOnlyDictionary<SdfMesh, SdfMeshRegionMesh> placements, out IGpuBuffer meshes, out long version, out bool unplaced) {
        lock (m_gate) {
            placements = m_placements;
            meshes = m_region.Buffer(slot: 0);
            version = m_version;
            unplaced = false;
            if (m_region.OwesMoves || m_region.OwesCarry || (m_unsubmitted != 0)) { return false; }

            // A successful check can become false only when placement changes or the destination loses backing.
            // Placement changes and trims move the store version, and page revocation moves the page revision.
            // A carried resize can change the accessible extent even if its covered pages keep their generations.
            var proof = m_probeProofs.GetValue(key: scene.GpuPlacementIdentity, derive: static _ => new ProbeProof());
            var pageRevision = m_region.PageRevision;
            var bytes = m_region.ByteCount;

            if (ReferenceEquals(objA: proof.Buffer, objB: meshes) && (proof.PlacementVersion == version) &&
                (proof.PageRevision == pageRevision) && (proof.Bytes == bytes)) {
                scene.Counters.Count(kind: SdfMeshIrradiance.PlacementChecksReused);
                return true;
            }

            scene.Counters.Count(kind: SdfMeshIrradiance.PlacementChecks);
            if (!scene.HasGpuPlacements(placements: placements, stands: (m_probeStands ??= StandsUnderGate))) { unplaced = true; return false; }
            (proof.Buffer, proof.PlacementVersion, proof.PageRevision, proof.Bytes) = (meshes, version, pageRevision, bytes);
            return true;
        }
    }

    private Func<SdfMesh, bool>? m_probeStands;

    /// <summary>Records the copies the region owes that no landing job carries (a grown region's carry and the moves of
    /// a compaction) into a residency's upload, ahead of its passes, so no pass reads a moved mesh at its new words, or
    /// a replaced buffer, before the copy that fills them. Records nothing when nothing is owed.</summary>
    /// <param name="client">The residency whose upload records them.</param>
    /// <param name="recorder">The recorder the upload records through.</param>
    /// <param name="commandBuffer">The upload's command buffer.</param>
    /// <param name="readers">The shader stages that read the region.</param>
    /// <returns>Whether a copy was recorded, so the residency reports the upload's submission
    /// (<see cref="SubmittedOwed"/>).</returns>
    internal bool RecordOwed(SdfWorldTables client, IGpuRecorder recorder, nint commandBuffer, GpuStage readers) {
        lock (m_gate) {
            if (m_disposed) { return false; }
            // A second upload by one residency since the moves were recorded has staged every row it draws again, and
            // every other residency stages again before it draws (NoteStoreChange): the words the moves left are free.
            if (m_arena.HoldsMoveSources && !m_region.OwesMoves && (m_unsubmitted == 0) && !m_moveWitnesses.Add(item: client)) {
                m_arena.ReleaseMoveSources();
                m_moveWitnesses.Clear();
                m_version++;
                m_fitOwed = true;
            }
            if (!m_region.OwesMoves && !m_region.OwesCarry) { return false; }
            // An upload slot whose upload has completed since the last service comes back before the take.
            if ((m_freeUploadSlots.Count == 0) && (m_retired.Count > 0)) { m_retired.Poll(timeline: m_device.Services.QueueSubmitter.Timeline, release: static replaced => replaced.Dispose()); }
            // Plan owes such a copy only while a slot is free, so a miss here breaks its invariant: the copy waits for the
            // next upload while this one's passes may read the words it moves. Counted, so a reading shows it.
            if (!m_freeUploadSlots.TryPop(result: out var slot)) {
                m_moveSlotMisses++;
                return false;
            }
            // The carry and the moves are device copies, recorded whether or not the words owed beside them could be
            // staged: a refused flush leaves those words owed for a later flush.
            try { m_region.Flush(slot: slot); } catch (GpuMemoryRefusedException) { m_refusals++; }
            GpuRegionCopyRecording.RecordFlushed(commandBuffer: commandBuffer, readers: readers, recorder: recorder, region: m_region, slot: slot);
            m_recordedCarryWords += m_pendingCarryWords;
            m_pendingCarryWords = 0L;
            m_unsubmitted++;
            m_retired.Hold(item: new UploadSlot(store: this, slot: slot), pendingUse: () => (m_unsubmitted > 0));
            return true;
        }
    }
    /// <summary>Reports that the upload a residency recorded the region's owed copies into has been submitted.</summary>
    internal void SubmittedOwed() {
        lock (m_gate) {
            if (m_unsubmitted > 0 && --m_unsubmitted == 0) {
                m_carriedWords += m_recordedCarryWords;
                m_recordedCarryWords = 0L;
            }
        }
    }
    // An upload slot coming back once the upload that recorded into it has completed.
    private sealed class UploadSlot(SdfMeshRegionStore store, int slot) : IDisposable {
        public void Dispose() {
            if (store.m_disposed) { return; }
            store.m_region.Retire(slot: slot);
            store.m_freeUploadSlots.Push(item: slot);
        }
    }

    /// <summary>Serves what the store owes outside a plan, on the frame thread once a prepared frame for each residency:
    /// releases what the device has finished reading, answers an account trim, and fits the mapped region again while a
    /// chunk the device refused waits. None of that is due on any one frame, so a frame that finds the store held by a
    /// plan or a landing on another thread leaves it to the next frame rather than waiting.</summary>
    internal bool Service() {
        var trimmed = false;
        // The published meshes whose planes no reader has held for a while let them go (SdfMesh.Restore.cs).
        SdfMesh.ReleaseIdle();
        if (!m_gate.TryEnter()) { return false; }
        try {
            if (m_disposed) { return false; }
            if (m_retired.Count > 0) { m_retired.Poll(timeline: m_device.Services.QueueSubmitter.Timeline, release: static replaced => replaced.Dispose()); }
            if (Interlocked.Exchange(location1: ref m_trimRequested, value: 0) != 0) {
                try {
                    trimmed = true;
                    SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Trims);
                    // A trim lets no published mesh's planes go before their idle window (SdfMesh.IdleSeconds): the reads
                    // that follow a landing (the irradiance scene's build, the trace judge, a coarser product's bake)
                    // would restore them at once, so an early release frees nothing and costs a store read and decode.
                    m_heldGrowthBytes = -1L;
                    _ = ForgetUnused();
                    // A mapped region gives the forgotten meshes' chunks back now, under the pressure that asked.
                    m_version++;
                    Cover(releaseOnly: true);
                    m_packing = m_region.Mapped;
                } finally {
                    MemoryAccount.Shared.CompleteDeferredTrim();
                }
            }
            ReapExchanges();
            if (m_packing) {
                // The queue door seals earlier submissions. An upload that is
                // still being recorded must be submitted or cancelled first.
                m_pageState = m_unsubmitted != 0 || m_retired.Count != 0
                    ? GpuPagePacking.Waiting : m_region.CompactPages(m_workspace);
                if (m_pageState == GpuPagePacking.Submitted) { m_packedPages++; }
                m_packing = m_pageState is GpuPagePacking.Submitted or GpuPagePacking.Waiting;
            } else if (!trimmed && m_backingRefused) { Cover(); }
            return trimmed;
        } finally {
            m_gate.Exit();
        }
    }
    // Forgets the placed meshes no name holds and what the store holds for them. A mapped region's chunks follow at its
    // next fit. True when a mesh was forgotten.
    private bool ForgetUnused() {
        if (!m_arena.TrimUnused()) { return false; }
        m_version++;
        ForgetArenaMeshes(except: null);
        return true;
    }

    /// <summary>Sets the diagnostic admission cap (<see cref="SdfMeshRegionArena.ForceLimit"/>) and plans again under
    /// it.</summary>
    /// <param name="bytes">The cap in bytes, or null to lift it.</param>
    public void ForceLimit(ulong? bytes) {
        lock (m_gate) {
            if (m_disposed) { return; }
            m_arena.ForceLimit(bytes: bytes);
            m_version++;
            ForgetArenaMeshes(except: null);
            Plan(planner: null);
        }
    }

    /// <inheritdoc/>
    public void Dispose() {
        lock (m_gate) {
            if (m_disposed) { return; }
            m_disposed = true;
            if (m_trimListening) { MemoryAccount.Shared.TrimRequested -= RequestTrim; m_trimListening = false; }
            if (Interlocked.Exchange(location1: ref m_trimRequested, value: 0) != 0) { MemoryAccount.Shared.CompleteDeferredTrim(); }
            DisposeExchanges();
            DisposeLanding();
            RetirePacks();
            m_owed.Clear();
            m_arena.Dispose();
            m_retired.Release(completed: ulong.MaxValue, release: static replaced => replaced.Dispose());
            m_probeScenes?.Dispose();
            m_workspace?.Dispose();
            m_packingHold?.Dispose();
            m_region.Dispose();
            m_staging.Dispose();
            m_grant.Dispose();
            m_hostCopies.Dispose();
            m_placements.Clear();
            m_pages.Clear();
            m_uses.Clear();
            m_unmeasured.Clear();
        }
    }

    /// <summary>Describes the store: the residencies attached, the bytes the region holds and its names use, what it
    /// owes, the arena's moves and compactions, its limits, the meshes it refuses now and those it refused and forgot in
    /// all, and the landing jobs.</summary>
    /// <returns>One line of <c>key=value</c> pairs.</returns>
    public string Describe() {
        lock (m_gate) {
            var shared = 0;
            var sharedWords = 0L;
            var variants = 0;
            var variantWords = 0L;

            foreach (var (mesh, use) in m_uses) {
                if (use.Count > 1) { shared++; sharedWords += (((long)SdfMeshRegion.PlacedWordsOf(mesh: mesh)) * (use.Count - 1)); }
                // A mesh renumbered from another is placed as its materials alone: the rest is the other's words.
                if (mesh.GeometrySource is not null) { variants++; variantWords += (SdfMeshRegion.WordsOf(mesh: mesh) - SdfMeshRegion.PlacedWordsOf(mesh: mesh)); }
            }

            return string.Create(provider: CultureInfo.InvariantCulture, handler: $"mesh-store residencies={m_clients.Count} region-held={Bytes}B region-mapped={m_region.DestinationBytes}B region-retiring={m_grant.Retiring}B page-slack={m_region.MappedSpareBytes}B page-packing={m_pageState} pages-copied={m_packedPages} region-used={(m_arena.Words * sizeof(uint))}B meshes={m_placements.Count} named={m_uses.Count} store-named={NamedBytes}B shared={shared} shared-saved={(sharedWords * sizeof(uint))}B variants={variants} variants-saved={(variantWords * sizeof(uint))}B written={(m_wordsWritten * sizeof(uint))}B owed-meshes={m_owed.Count} moved={m_moved} compactions={m_arena.Compactions} compacted={m_arena.CompactionMoves}/{(m_arena.CompactionWords * sizeof(uint))}B gpu-carried={m_carriedWords * sizeof(uint)}B gpu-moved={m_gpuMoves}/{(m_gpuMovedWords * sizeof(uint))}B move-sources={(m_arena.HoldsMoveSources ? "held" : "none")} move-slot-misses={m_moveSlotMisses} region-limit={(m_arena.LimitWords * sizeof(uint))}B region-held-limit={((m_arena.HeldLimitWords == long.MaxValue) ? "none" : $"{(m_arena.HeldLimitWords * sizeof(uint))}B")} arena-held={(m_arena.HeldWords * sizeof(uint))}B arena-placed={(m_arena.PlacedWords * sizeof(uint))}B shed={m_arena.Shed} displaced={m_arena.Displaced} priority-plans={m_arena.PriorityPlans} staging-refused={m_region.StagingRefusals} refused={m_arena.Refused.Count} ahead={m_arena.AheadCount} ahead-refused={m_arena.AheadRefused.Count} refusals={m_refusals} forgotten={m_forgotten} {DescribeLandingJobs()} | {m_probeScenes?.Describe() ?? "probe-scenes none"}");
        }
    }
    /// <summary>Gets the bytes of the region's buffers, by the memory they live in.</summary>
    public GpuMemoryBytes OwnedBytes { get { lock (m_gate) { return (m_disposed ? default : m_region.OwnedBytes); } } }

    private SdfMeshProbeScenes? m_probeScenes;

    /// <summary>Gets the probe trace's scene words of every residency attached to the store, created at the first ask,
    /// or <see langword="null"/> once the store is disposed. It records with the region's copy pipeline and goes with
    /// the store.</summary>
    internal SdfMeshProbeScenes? ProbeScenes {
        get {
            lock (m_gate) {
                if (m_disposed) { return null; }
                return (m_probeScenes ??= new SdfMeshProbeScenes(copyPipeline: m_copyPipeline, device: m_device));
            }
        }
    }
    /// <summary>Gets the probe scenes once created, without creating them, or <see langword="null"/>.</summary>
    internal SdfMeshProbeScenes? ProbeScenesIfCreated { get { lock (m_gate) { return (m_disposed ? null : m_probeScenes); } } }
    /// <summary>Gets whether the region's device copies are owed or in flight: a compaction's moves or a grown or
    /// replaced region's carry not yet recorded (<see cref="RecordOwed"/>), or recorded into an upload the device has not
    /// completed. The meshes stand at the words those copies write, so a residency's readiness waits on them; a still
    /// frame opens an upload for owed copies (<see cref="OwesUploadCopies"/>), so they always complete. Safe to read from
    /// any thread.</summary>
    internal bool CopiesOutstanding {
        get {
            lock (m_gate) {
                if (m_disposed) { return false; }
                // Service and RecordOwed reclaim slots on the submitter. A readiness read on a worker must
                // never checkpoint the queue or dispose the objects that checkpoint releases.
                return m_region.OwesMoves || m_region.OwesCarry || m_freeUploadSlots.Count < UploadSlots;
            }
        }
    }
    /// <summary>Gets whether standing meshes' words are in transit: a compaction's moves or a grown or replaced region's
    /// carry not yet recorded (<see cref="RecordOwed"/>), or moved meshes' former words still held because not every
    /// residency has uploaded twice since (<see cref="SdfMeshRegionArena.HoldsMoveSources"/>). A move's copy may be
    /// recorded into another residency's upload, submitted after one that already reads the record naming the new words,
    /// so until the sources are released a read of a moved mesh may precede its copy. Safe to read from any thread.</summary>
    internal bool OwesStandingCopies {
        get {
            lock (m_gate) { return (!m_disposed && (m_region.OwesMoves || m_region.OwesCarry || m_arena.HoldsMoveSources)); }
        }
    }
    /// <summary>Gets whether the store owes copies only a residency's upload carries (<see cref="RecordOwed"/> and
    /// <see cref="SdfMeshProbeScenes.RecordOwed"/>): a compaction's moves, a grown region's carry, or the probe scenes'
    /// words. Nothing a view's signature reads moves while they wait, so a frame whose views all stand still opens an
    /// upload for them (<see cref="SdfWorldPasses.ReadsPrepared"/>). Safe to read from any thread.</summary>
    internal bool OwesUploadCopies {
        get {
            lock (m_gate) {
                if (m_disposed) { return false; }
                if (m_region.OwesMoves || m_region.OwesCarry) { return true; }
            }
            return (ProbeScenesIfCreated?.OwesCopies ?? false);
        }
    }
}
