using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Puck.Abstractions;
using Puck.Abstractions.Waiting;
using Puck.DirectX.Apis;
using Puck.DirectX.Interop;
using Windows.Win32.Graphics.Direct3D12;

namespace Puck.DirectX;

/// <summary>
/// The heaps one device places its buffers and images in, in place of a committed resource each: a
/// <see cref="GpuMemoryPool{TKey, TBlock}"/> of heaps up to <see cref="HeapBytes"/> per heap type, resource category (buffers,
/// render-target or depth textures, other textures, kept apart as resource heap tier 1 asks; a texture on a shared or
/// flagged heap stays committed, see <see cref="DirectXTextures.Create"/>) and role, each resource placed at an offset aligned
/// as the device reports for it. The pool's policy decides which heap a resource takes and when a heap goes. The device's
/// memory counts (<see cref="GpuDeviceMemoryWork"/>) count heaps, the memory the device actually holds, and name each
/// placed resource's range to its family (<see cref="GpuDeviceMemoryWork.CountPlaced"/>); a placed
/// resource's release (<see cref="DirectXDeviceMemory.CountReleased"/>) returns its range and its name (<see cref="Release"/>), found
/// through a token the resource itself carries (private data under <see cref="TokenKey"/>), never through its address,
/// which a later resource may reuse. A placed resource holds its heap, so releasing the arena's reference never frees
/// memory a resource still sits in: <see cref="FreeAll"/> releases every heap once as the device is torn down, whatever
/// resources a device loss left in them, and retires the arena, which then places nothing; a resource released after it
/// returns no range. Thread-safe: a resource is created inside the pool's lock, so one device's placed creations run one
/// at a time and none overlaps <see cref="FreeAll"/>.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXHeapArena {
    /// <summary>The ceiling for shared heaps.</summary>
    public const ulong HeapBytes = GpuMemoryBlocks.MaximumBytes;
    /// <summary>The bytes of a heap kept for tiles (<see cref="PlaceTiles"/>): a few of a mapped buffer's chunks, so a heap
    /// empties, and is freed once idle, once those few are unmapped. A buffer gives chunks back scattered across the heaps that
    /// backed them, and a heap holding many chunks strands most of what a shrink returns.</summary>
    public const ulong TileHeapBytes = (4UL << 20);

    /// <summary>The private-data key a placed resource carries its token under.</summary>
    public static readonly Guid TokenKey = new(g: "4f6b1c2e-8a0d-4e57-9b3f-2d7c6a1e5b90");

    // Every placed resource of every arena, by the token it carries, so a release that names only the resource finds its
    // range and the name its family holds in the counts.
    private static readonly ConcurrentDictionary<long, (DirectXHeapArena Arena, GpuMemoryPlacement<nint> Placement, long Name)> Placed = [];

    private static long Tokens;

    private readonly IDirectXCommandCalls m_calls;
    private readonly nint m_device;
    private readonly GpuDeviceMemoryWork? m_memory;
    // Whether the device implements residency priorities, which the arena then passes the priority of each family it
    // creates for (GpuDeviceMemoryWork.Priorities); without it every heap is made at the default priority.
    private readonly bool m_prioritized;
    // A key's Tiles marks the heaps that back reserved buffers' tiles (PlaceTiles), kept apart from placed resources, so
    // a resource that never moves cannot pin a heap whose tiles a shrinking buffer gives back. Its Priority is the
    // residency priority every resource in the heap was created at, which the heap is set to.
    private readonly record struct HeapKey(D3D12_HEAP_TYPE Type, D3D12_HEAP_FLAGS Category, GpuMemoryRole Role, bool Tiles, GpuResidencyPriority Priority);

    private readonly GpuMemoryPool<HeapKey, nint> m_pool;
    // The heaps kept for tiles, of TileHeapBytes each.
    private readonly GpuMemoryPool<HeapKey, nint> m_tiles;

    /// <summary>Initializes a new instance of the <see cref="DirectXHeapArena"/> class.</summary>
    /// <param name="calls">The device calls it makes.</param>
    /// <param name="device">The device, which keys its memory counts.</param>
    /// <param name="memory">The device's memory counts, or <see langword="null"/>.</param>
    /// <param name="prioritized">Whether the device implements residency priorities
    /// (<see cref="GpuBackingSupport.MemoryPriority"/>), so the heaps of an owner marked in
    /// <see cref="GpuDeviceMemoryWork.Priorities"/> are set to its priority.</param>
    /// <param name="creations">The device's creations gate, which its release closes before it frees the arena, so a
    /// heap the provisioning thread is creating holds it (<see cref="GpuMemoryPool{TKey, TBlock}"/>); or
    /// <see langword="null"/> for an arena freed only once no provision can run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="calls"/> is <see langword="null"/>.</exception>
    public DirectXHeapArena(IDirectXCommandCalls calls, nint device, GpuDeviceMemoryWork? memory, bool prioritized = false, ReleaseGate? creations = null) {
        ArgumentNullException.ThrowIfNull(argument: calls);

        m_calls = calls;
        m_device = device;
        m_memory = memory;
        m_prioritized = prioritized;
        m_pool = new(admit: Admit, allocate: Allocate, blockBytes: HeapBytes, device: creations, free: (heap, _) => Free(heap: heap));
        m_tiles = new(admit: Admit, allocate: Allocate, blockBytes: TileHeapBytes, device: creations, free: (heap, _) => Free(heap: heap));
        if (m_memory is not null) { m_memory.TrimRequested += Trim; }
    }

    /// <summary>Gets the heaps the arena holds now.</summary>
    public int Heaps => (m_pool.Blocks + m_tiles.Blocks);

    /// <summary>Releases empty heaps and marks held heaps for release after their last fenced placement returns.</summary>
    public void Trim() {
        m_pool.Trim();
        m_tiles.Trim();
    }
    /// <summary>Creates a resource placed in a heap of a type: one with room, or a new one.</summary>
    /// <param name="description">The resource's description.</param>
    /// <param name="heapType">The heap type it lives on.</param>
    /// <param name="initialState">The state it is created in.</param>
    /// <param name="clearValue">Its optimized clear value, or <see langword="null"/>.</param>
    /// <param name="role">What its memory is for, which decides whether its heap is counted.</param>
    /// <param name="family">The family its placement is named to in the counts (<see cref="GpuObjectName.MemoryFamily"/>).</param>
    /// <returns>The resource, owned by the caller, who reports its release (<see cref="DirectXDeviceMemory.CountReleased"/>).</returns>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">A creation failed for another reason.</exception>
    /// <exception cref="ObjectDisposedException">The arena was retired (<see cref="FreeAll"/>).</exception>
    public ID3D12Resource* Create(in D3D12_RESOURCE_DESC description, D3D12_HEAP_TYPE heapType, D3D12_RESOURCE_STATES initialState, D3D12_CLEAR_VALUE? clearValue, GpuMemoryRole role, string family) {
        var resourceDescription = description;
        var sized = description;
        var info = m_calls.AllocationInfo(description: &sized);
        var category = ((description.Dimension == D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER)
            ? D3D12_HEAP_FLAGS.D3D12_HEAP_FLAG_ALLOW_ONLY_BUFFERS
            : (((description.Flags & (D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET | D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL)) != 0)
                ? D3D12_HEAP_FLAGS.D3D12_HEAP_FLAG_ALLOW_ONLY_RT_DS_TEXTURES
                : D3D12_HEAP_FLAGS.D3D12_HEAP_FLAG_ALLOW_ONLY_NON_RT_DS_TEXTURES));
        var hasClear = clearValue.HasValue;
        var clear = clearValue.GetValueOrDefault();

        // The resource is created and registered under the pool's lock, so FreeAll, which takes it too, never releases its
        // heap between the placement and the creation, and its sweep of Placed sees every resource the arena created.
        var growth = GpuMemoryBlocks.SharedBytes(role: role, limit: m_memory?.PlacementLimit(device: m_device, role: role));
        return ((ID3D12Resource*)m_pool.Place(alignment: info.Alignment, key: new HeapKey(Type: heapType, Category: category, Role: role, Tiles: false, Priority: ((role == GpuMemoryRole.DeviceLocal) ? PriorityOf(family: family) : GpuResidencyPriority.Normal)), payer: family, size: info.SizeInBytes, sharedBytes: growth, bind: placement => {
            var placedDescription = resourceDescription;
            var placedClear = clear;
            ID3D12Resource* resource = null;

            m_calls.CreatePlacedResource(
                clearValue: (hasClear ? &placedClear : null),
                description: &placedDescription,
                heap: ((ID3D12Heap*)placement.Native),
                initialState: initialState,
                offset: placement.Offset,
                resource: &resource
            ).ThrowIfFailed(calls: m_calls, operation: "ID3D12Device::CreatePlacedResource");

            var token = Interlocked.Increment(location: ref Tokens);
            var tagged = m_calls.Tag(key: TokenKey, resource: resource, value: token);

            if (tagged.Failed) {
                m_calls.ReleaseResource(resource: resource);
                tagged.ThrowIfFailed(calls: m_calls, operation: "ID3D12Object::SetPrivateData");
            }
            Placed[token] = (this, placement, (m_memory?.CountPlaced(allocation: placement.Native, bytes: checked((long)placement.Size), device: m_device, family: family) ?? 0L));

            return ((nint)resource);
        }));
    }
    /// <summary>Sets a committed resource the device creates beside the arena's placed ones (a texture on a shared or
    /// flagged heap) to the residency priority its family was marked with, which the arena sets its heaps to alike; a family
    /// with none, and a device without residency priorities, leave it at the default.</summary>
    /// <param name="resource">The committed resource.</param>
    /// <param name="family">The family its memory is attributed to (<see cref="GpuObjectName.MemoryFamily"/>).</param>
    /// <param name="description">The resource's description, which sizes what the device's counts report.</param>
    public void Prioritize(ID3D12Resource* resource, string family, in D3D12_RESOURCE_DESC description) {
        var priority = PriorityOf(family: family);

        if ((priority != GpuResidencyPriority.Normal) && m_calls.SetResidencyPriority(pageable: resource, priority: priority)) {
            var sized = description;

            m_memory?.CountPrioritized(bytes: checked((long)m_calls.AllocationInfo(description: &sized).SizeInBytes));
        }
    }
    // The priority the objects of a family are created at: the one its owner was marked with, where the device passes
    // priorities at all.
    private GpuResidencyPriority PriorityOf(string family) =>
        ((m_prioritized && (m_memory is not null)) ? m_memory.Priorities.Of(family: family) : GpuResidencyPriority.Normal);
    // The heaps kept for tiles alone.
    private static HeapKey TileKey =>
        new(Type: D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, Category: D3D12_HEAP_FLAGS.D3D12_HEAP_FLAG_ALLOW_ONLY_BUFFERS, Role: GpuMemoryRole.DeviceLocal, Tiles: true, Priority: GpuResidencyPriority.Normal);

    /// <summary>Gets the bytes of the heaps kept for tiles that no run of tiles holds: device memory the arena already
    /// holds, which only <see cref="PlaceTiles"/> takes. A heap is freed only once every run in it is returned, so tiles
    /// returned from many heaps leave this room behind them.</summary>
    public ulong SpareTileBytes => m_tiles.FreeBytes(key: TileKey);
    /// <summary>Makes sure the heaps kept for tiles hold <paramref name="bytes"/> unplaced before a reserved buffer places
    /// a burst of runs, on a thread that defers block creation (<see cref="GpuMemoryProvisioning.Defer"/>): when they do
    /// not, the heaps the shortfall needs are made on the provisioning thread and the burst is refused as deferred
    /// (<see cref="GpuMemoryPool{TKey, TBlock}.EnsureRoom"/>). On any other thread it does nothing.</summary>
    /// <param name="bytes">The bytes of the runs the burst places.</param>
    /// <param name="family">The family the runs are named to, whose reservation pays for a heap the burst makes.</param>
    /// <exception cref="GpuMemoryRefusedException">The room is being made, or the last heap made for tiles was
    /// refused.</exception>
    /// <exception cref="ObjectDisposedException">The arena was retired (<see cref="FreeAll"/>).</exception>
    public void EnsureTileRoom(ulong bytes, string family) => m_tiles.EnsureRoom(bytes: bytes, key: TileKey, payer: family);
    /// <summary>Places a run of 64 KiB tiles a reserved buffer maps (<see cref="DirectXGpuMappedBuffer"/>): a range of a
    /// default-heap buffer heap kept for tiles alone, admitted and counted as any heap is, and named to the family in the
    /// counts. The caller maps it and gives it back through <see cref="ReturnTiles"/> once no queue reads it.</summary>
    /// <param name="bytes">The run's bytes; a whole number of tiles, at most half of <see cref="TileHeapBytes"/> to share
    /// a heap.</param>
    /// <param name="family">The family the run is named to in the counts (<see cref="GpuObjectName.MemoryFamily"/>),
    /// whose reservation pays for a heap the run makes.</param>
    /// <returns>The run's placement: its heap and offset.</returns>
    /// <exception cref="GpuMemoryRefusedException">The account or the device refused a new heap; nothing was placed.</exception>
    /// <exception cref="ObjectDisposedException">The arena was retired (<see cref="FreeAll"/>).</exception>
    public DirectXTilePlacement PlaceTiles(ulong bytes, string family) => m_tiles.Place(
        alignment: DirectXGpuMappedBuffer.TileBytes,
        key: TileKey,
        payer: family,
        size: bytes,
        bind: placement => new DirectXTilePlacement(
            Name: (m_memory?.CountPlaced(allocation: placement.Native, bytes: checked((long)placement.Size), device: m_device, family: family) ?? 0L),
            Placement: placement
        )
    );
    /// <summary>Gives back a run of tiles <see cref="PlaceTiles"/> placed, once no queue reads it: its name leaves the
    /// counts and its range returns to its heap, which the pool frees once it has stood empty for
    /// <see cref="GpuMemoryPool{TKey, TBlock}.IdleSeconds"/>. A retired arena takes nothing
    /// back.</summary>
    /// <param name="tiles">The run's placement.</param>
    public void ReturnTiles(DirectXTilePlacement tiles) {
        if (tiles.Name != 0) { _ = m_memory?.CountUnplaced(token: tiles.Name); }
        m_tiles.Return(placement: tiles.Placement);
    }

    internal GpuPagePacking ReserveHoles(ReadOnlySpan<DirectXTilePlacement?> pages, List<GpuPageMove<DirectXTilePlacement>> moves) =>
        m_tiles.ReserveHoles(pages, DirectXGpuMappedBuffer.TileBytes, static page => page.Placement,
            static hole => new DirectXTilePlacement(hole, 0L), moves);

    internal void Transfer(DirectXTilePlacement old, DirectXTilePlacement destination) {
        if (old.Name != 0L) { m_memory!.MovePlacement(m_device, destination.Placement.Native, old.Name); }
    }
    /// <summary>Returns the range a placed resource held, as the resource is released.</summary>
    /// <param name="resource">The resource.</param>
    /// <param name="calls">The calls that read its token, or <see langword="null"/> for the resource's device's own.</param>
    /// <returns>Whether an arena placed it.</returns>
    public static bool Release(nint resource, IDirectXCommandCalls? calls = null) {
        if (Placed.IsEmpty) {
            return false;
        }
        if (!(calls ?? new DirectXDeviceCommandCalls(device: null)).TryReadTag(key: TokenKey, resource: ((ID3D12Resource*)resource), value: out var token) || !Placed.TryRemove(key: token, value: out var placed)) {
            return false;
        }
        if (placed.Name != 0) { _ = placed.Arena.m_memory?.CountUnplaced(token: placed.Name); }
        placed.Arena.m_pool.Return(placement: placed.Placement);

        return true;
    }
    /// <summary>Releases every heap once, as the device is released, and retires the arena. A second call does
    /// nothing.</summary>
    public void FreeAll() {
        _ = m_tiles.FreeAll();
        if (!m_pool.FreeAll()) {
            return;
        }
        if (m_memory is not null) { m_memory.TrimRequested -= Trim; }
        foreach (var (token, placed) in Placed) {
            if (ReferenceEquals(objA: placed.Arena, objB: this)) { _ = Placed.TryRemove(key: token, value: out _); }
        }
    }

    // Asks the ledger for the heap at its size, creates it and counts it in the segment its type's memory pool lies in.
    // A heap the account or the device refuses is never created, and its grant is handed back.
    // Asks the ledger for a heap's bytes, on the placing thread.
    private GpuMemoryGrant? Admit(GpuMemoryBlockRequest<HeapKey> request) {
        var properties = new D3D12_HEAP_PROPERTIES { Type = request.Key.Type };

        return m_memory?.Admit(
            bytes: checked((long)request.Bytes),
            device: m_device,
            family: null,
            payer: request.Payer,
            payerBytes: checked((long)request.PayerBytes),
            role: request.Key.Role,
            segment: DirectXDeviceMemory.SegmentOf(calls: m_calls, heap: in properties, segments: m_memory.SegmentsOf(device: m_device))
        );
    }
    // Creates an admitted heap and counts it, on the placing thread or the provisioning thread.
    private nint Allocate(GpuMemoryBlockRequest<HeapKey> request, GpuMemoryGrant? grant) {
        Span<long> marks = stackalloc long[AllocateSteps.Length + 1];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        var key = request.Key;
        var description = new D3D12_HEAP_DESC {
            Flags = key.Category,
            Properties = new D3D12_HEAP_PROPERTIES { Type = key.Type },
            SizeInBytes = request.Bytes,
        };
        ID3D12Heap* heap = null;

        DirectXDeviceMemory.Settle(calls: m_calls, grant: grant, operation: "ID3D12Device::CreateHeap", result: m_calls.CreateHeap(description: &description, heap: &heap));
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (grant is not null) { m_memory!.CountAllocated(allocation: ((nint)heap), grant: grant); }
        // A refused priority leaves the heap at the default, which is a working heap.
        if ((key.Priority != GpuResidencyPriority.Normal) && m_calls.SetResidencyPriority(pageable: heap, priority: key.Priority)) { m_memory?.CountPrioritized(bytes: checked((long)request.Bytes)); }
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: AllocateSteps, source: "Puck.DirectX", tag: $"[d3d12.heap] long create for {request.Payer ?? "no family"} on {Thread.CurrentThread.Name ?? "an unnamed thread"}", countName: "bytes", count: checked((long)request.Bytes));

        return ((nint)heap);
    }
    // The parts of creating a heap the long-steps line names: the device's creation, and counting and prioritizing it.
    private static readonly string[] AllocateSteps = ["create", "count"];
    // Releases a heap and counts its release; the device's teardown and an emptied heap release alike.
    private void Free(nint heap) {
        _ = m_memory?.CountReleased(allocation: heap, device: m_device);
        m_calls.ReleaseHeap(heap: ((ID3D12Heap*)heap));
    }
}
