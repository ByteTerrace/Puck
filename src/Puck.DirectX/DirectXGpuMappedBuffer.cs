using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.Abstractions;
using Puck.DirectX.Apis;
using Puck.DirectX.Interop;
using Puck.Maths;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Security;
using Windows.Win32.System.Com;

namespace Puck.DirectX;

/// <summary>A run of 64 KiB tiles a reserved buffer maps: its range in a tile heap and the name its family holds in the
/// device's memory counts (<see cref="DirectXHeapArena.PlaceTiles"/>).</summary>
/// <param name="Placement">The range in its heap.</param>
/// <param name="Name">The token of the name the range holds in the counts, or zero where nothing counts it.</param>
public readonly record struct DirectXTilePlacement(GpuMemoryPlacement<nint> Placement, long Name);

/// <summary>
/// Implements <see cref="IGpuMappedBuffer"/> on Direct3D 12: a reserved buffer (<c>ID3D12Device::CreateReservedResource</c>)
/// whose 64 KiB tiles are mapped a chunk at a time (<see cref="ChunkTiles"/> tiles) to runs of the device's tile heaps
/// (<see cref="DirectXHeapArena.PlaceTiles"/>), through <c>ID3D12CommandQueue::UpdateTileMappings</c> on the device's queue.
/// <para>Invariant: a chunk is writable in <see cref="Pages"/> only while its tiles are mapped ahead of every submission
/// that may write it, and its tiles return to their heap only after the queue no longer reads them. <see cref="Map"/>
/// queues a chunk's mapping through <see cref="DirectXDeviceContext.CommandQueueHandle"/>, the door that first hands the
/// open batch's recorded lists to the queue, so every list recorded later executes after the mapping, and only then marks
/// the chunk writable. <see cref="Unmap"/> revokes a chunk at once and leaves its unmapping to the release its caller
/// retires behind the chunk's readers; the release queues the unmapping and a signal of the buffer's own fence after it,
/// and a run returns to its heap only once that fence has passed, or, when the queue refuses the signal, once the queue
/// has been drained behind the unmapping (<see cref="DirectXCommandCalls.SignalNextOrDrain"/>), so no heap is freed or
/// range reused while the queue may still map it and no run is lost to the heaps. A removed device's runs go back with
/// its heaps (<see cref="DirectXHeapArena.FreeAll"/>). The reserved resource holds no memory of its own: every counted
/// byte is a tile run's.</para>
/// <para>Called on the device's frame thread, as the region that owns it is.</para>
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXGpuMappedBuffer : IGpuMappedBuffer {
    /// <summary>The bytes of one tile of a reserved buffer.</summary>
    public const ulong TileBytes = (64UL << 10);
    /// <summary>The tiles one mapping covers: 1 MiB, so a residency whose region holds a few draw records backs a chunk,
    /// not a heap, and a 4 GiB reservation's page table stays a few thousand chunks.</summary>
    public const uint ChunkTiles = 16U;

    /// <summary>The private-data key every reserved buffer carries (<see cref="IsReserved"/>), so a reader that must know
    /// whether a buffer lies on a heap asks the resource itself rather than <c>ID3D12Resource::GetHeapProperties</c>,
    /// which a reserved resource refuses with a debug-layer error.</summary>
    public static readonly Guid ReservedKey = new(g: "b3c1f0a7-5d2e-4f8b-9a61-7e4d2c9b0f15");

    private readonly DirectXDeviceContext m_context;
    // The arena and device the buffer was created on: a lost device's successor has its own, which never takes these tiles.
    private readonly DirectXHeapArena m_arena;
    private readonly nint m_device;
    private readonly string m_family;
    // Each chunk's tile run while it is mapped; null where it holds no backing.
    private readonly DirectXTilePlacement?[] m_chunks;
    private readonly uint m_tiles;

    // Tile runs whose chunks were released, each behind the fence value signaled after the queue's update that took them
    // out of the buffer; a run returns to its heap only once the fence reaches it, so no heap is freed or range reused
    // while the buffer may still map it.
    private readonly GpuRetirementQueue<DirectXTilePlacement> m_returning = new();
    private readonly Action<DirectXTilePlacement> m_returnTiles;
    private readonly nint m_fence;

    private nint m_resource;
    private ulong m_mapped;
    // The release fence's next value, advanced only by a signal that reached the queue (DirectXCommandCalls.SignalNext),
    // so every value below it is one the queue will set.
    private ulong m_nextFenceValue = 1UL;
    private bool m_disposed;

    private DirectXGpuMappedBuffer(DirectXDeviceContext context, in DirectXDeviceHold hold, nint resource, ulong sizeBytes, string family) {
        m_context = context;
        m_arena = hold.HeapArena;
        m_returnTiles = m_arena.ReturnTiles;
        m_device = ((nint)hold.Device);
        hold.Device->CreateFence(Flags: default, InitialValue: 0, ppFence: out ID3D12Fence* fence);
        m_fence = ((nint)fence);
        m_resource = resource;
        m_family = family;
        SizeBytes = sizeBytes;
        m_tiles = checked((uint)sizeBytes.CeilingDivide(divisor: TileBytes));
        m_chunks = new DirectXTilePlacement?[m_tiles.CeilingDivide(divisor: ChunkTiles)];
        Pages = new GpuBufferPages(bytes: ((long)sizeBytes), pageBytes: ((int)ChunkBytes), writable: false);
    }

    /// <inheritdoc/>
    public nint BufferHandle => m_resource;
    /// <inheritdoc/>
    public ulong SizeBytes { get; }
    /// <inheritdoc/>
    public GpuBufferPages Pages { get; }
    /// <inheritdoc/>
    public ulong ChunkBytes => MappingBytes;

    // The bytes one mapping covers, every reserved buffer's alike.
    private const ulong MappingBytes = (ChunkTiles * TileBytes);

    /// <summary>Returns whether a device creates reserved buffers (<see cref="TryCreate"/>): reserved resources at tier
    /// 2 or above, since tier 1 leaves an unmapped tile's reads undefined, on a device created with
    /// <see cref="GpuOptionalCapabilities.MappedBuffers"/>, which the host may withhold.</summary>
    /// <param name="context">The device context.</param>
    /// <returns><see langword="true"/> when <see cref="TryCreate"/> creates a buffer on the device.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public static bool IsSupported(DirectXDeviceContext context) {
        ArgumentNullException.ThrowIfNull(argument: context);

        return (((context.Capabilities?.ReservedResourcesTier ?? 0U) >= 2U) && (context.Capabilities?.Has(required: GpuOptionalCapabilities.MappedBuffers) ?? false));
    }
    /// <summary>Returns the bytes one mapping of a reserved buffer on a device covers (<see cref="ChunkBytes"/>), or
    /// zero where the device creates none (<see cref="IsSupported"/>).</summary>
    /// <param name="context">The device context.</param>
    /// <returns>The bytes, or zero.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public static ulong ChunkBytesOn(DirectXDeviceContext context) => (IsSupported(context: context) ? MappingBytes : 0UL);
    /// <inheritdoc/>
    public ulong MappedBytes => m_mapped;
    /// <inheritdoc/>
    public ulong SpareBytes => m_arena.SpareTileBytes;
    /// <inheritdoc/>
    public void EnsureRoom(ulong bytes) => m_arena.EnsureTileRoom(bytes: bytes, family: m_family);

    /// <summary>Creates a reserved buffer with no tile mapped, where the device has reserved resources at tier 2 or above
    /// (tier 1 leaves an unmapped tile's reads undefined).</summary>
    /// <param name="context">The device context it is created on.</param>
    /// <param name="sizeBytes">The bytes of address range to reserve; not zero.</param>
    /// <param name="usage">The usages; <see cref="GpuBufferUsage.Storage"/> allows unordered access.</param>
    /// <param name="name">The buffer's debug name, whose family names every tile run it maps.</param>
    /// <returns>The buffer, owned by the caller, or <see langword="null"/> where the device has no such tier.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">The creation failed for another reason.</exception>
    public static DirectXGpuMappedBuffer? TryCreate(DirectXDeviceContext context, ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) {
        ArgumentNullException.ThrowIfNull(argument: context);
        GpuBufferUsages.Validate(sizeBytes: sizeBytes, usage: usage);

        using var hold = context.HoldDevice();

        if (!IsSupported(context: context)) {
            return null;
        }

        var calls = new DirectXDeviceCommandCalls(device: hold.Device);
        var description = new D3D12_RESOURCE_DESC {
            DepthOrArraySize = 1,
            Dimension = D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER,
            Flags = (((usage & GpuBufferUsage.Storage) != 0) ? D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS : D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_NONE),
            Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
            Height = 1,
            Layout = D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            MipLevels = 1,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, },
            Width = sizeBytes,
        };
        ID3D12Resource* resource = null;

        calls.CreateReservedResource(description: &description, initialState: DirectXGpuBufferFactory.DeviceLocalState, resource: &resource)
            .ThrowIfFailed(calls: calls, operation: "ID3D12Device::CreateReservedResource");

        var tagged = calls.Tag(key: ReservedKey, resource: resource, value: 1L);

        if (tagged.Failed) {
            calls.ReleaseResource(resource: resource);
            tagged.ThrowIfFailed(calls: calls, operation: "ID3D12Object::SetPrivateData");
        }
        context.Services.Naming.Name(handle: ((nint)resource), kind: GpuObjectKind.Buffer, name: in name);

        return new DirectXGpuMappedBuffer(context: context, family: name.MemoryFamily(), hold: in hold, resource: ((nint)resource), sizeBytes: sizeBytes);
    }

    /// <summary>Returns whether a buffer is a reserved buffer this type created: one that lies on no heap and is
    /// device-local.</summary>
    /// <param name="resource">The buffer's <c>ID3D12Resource</c>; not zero.</param>
    /// <returns><see langword="true"/> when the resource carries <see cref="ReservedKey"/>.</returns>
    public static bool IsReserved(nint resource) =>
        new DirectXDeviceCommandCalls(device: null).TryReadTag(key: ReservedKey, resource: ((ID3D12Resource*)resource), value: out _);
    /// <inheritdoc/>
    public void Map(ulong offset, ulong bytes) {
        ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
        GpuMappedChunks.RequireRange(bytes: bytes, offset: offset, sizeBytes: SizeBytes);
        Span<long> marks = stackalloc long[MapSteps.Length + 1];

        marks[0] = Stopwatch.GetTimestamp();
        ReturnCompleted();
        marks[1] = Stopwatch.GetTimestamp();
        if (bytes == 0UL) { return; }

        var (first, last) = GpuMappedChunks.Touched(bytes: bytes, chunkBytes: ChunkBytes, offset: offset);
        // A chunk's tiles may need a new heap, a creation on the device, so the device is held while they are placed and
        // mapped; a device that replaced this buffer's maps nothing of it.
        using var hold = m_context.HoldDevice();

        if (((nint)hold.Device) != m_device) {
            throw new DeviceLostException(message: "The Direct3D 12 device this mapped buffer was created on has been replaced.");
        }

        var arena = m_arena;
        var taken = new List<(int Chunk, DirectXTilePlacement Tiles)>();
        var wanted = 0UL;

        for (var chunk = first; (chunk <= last); chunk++) {
            if (m_chunks[chunk] is null) { wanted += (TilesOf(chunk: chunk) * TileBytes); }
        }
        // A thread that defers block creation asks for every heap the burst lacks at once, before it takes any run.
        arena.EnsureTileRoom(bytes: wanted, family: m_family);

        // Every run is placed before any is mapped, so a refusal gives back what it took and maps nothing.
        try {
            for (var chunk = first; (chunk <= last); chunk++) {
                if (m_chunks[chunk] is null) { taken.Add(item: (chunk, arena.PlaceTiles(bytes: (TilesOf(chunk: chunk) * TileBytes), family: m_family))); }
            }
        } catch {
            foreach (var (_, tiles) in taken) { arena.ReturnTiles(tiles: tiles); }

            throw;
        }
        if (taken.Count == 0) { return; }
        marks[2] = Stopwatch.GetTimestamp();

        var calls = new DirectXDeviceCommandCalls(device: hold.Device);
        var queue = ((ID3D12CommandQueue*)m_context.CommandQueueHandle);
        var firstTiles = new uint[taken.Count];
        var tileCounts = new uint[taken.Count];
        var heapFirstTiles = new uint[taken.Count];
        var mapped = new bool[taken.Count];

        // One update per heap the runs were placed in, mapping every run placed there: each update is a paging operation
        // the system takes in its own call, so a growth of many chunks costs a call per heap rather than one per chunk.
        for (var at = 0; (at < taken.Count); at++) {
            if (mapped[at]) { continue; }

            var heap = taken[at].Tiles.Placement.Native;
            var runs = 0;

            for (var other = at; (other < taken.Count); other++) {
                var (chunk, tiles) = taken[other];

                if (mapped[other] || (tiles.Placement.Native != heap)) { continue; }
                firstTiles[runs] = (((uint)chunk) * ChunkTiles);
                tileCounts[runs] = TilesOf(chunk: chunk);
                heapFirstTiles[runs] = ((uint)(tiles.Placement.Offset / TileBytes));
                mapped[other] = true;
                runs++;
            }
            calls.UpdateTileMappings(
                firstTiles: firstTiles.AsSpan(start: 0, length: runs),
                heap: ((ID3D12Heap*)heap),
                heapFirstTiles: heapFirstTiles.AsSpan(start: 0, length: runs),
                queue: queue,
                resource: ((ID3D12Resource*)m_resource),
                tileCounts: tileCounts.AsSpan(start: 0, length: runs)
            );
        }
        foreach (var (chunk, tiles) in taken) {
            m_chunks[chunk] = tiles;
            m_mapped += tiles.Placement.Size;
            Pages.SetWritable(count: 1, firstPage: chunk, writable: true);
        }
        marks[3] = Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: MapSteps, source: "Puck.DirectX", tag: "[d3d12.mapped] long map", countName: "chunks", count: taken.Count);
    }
    // The parts of a growth the long-steps line names: giving back runs whose unmapping completed, placing the new runs'
    // tiles in heaps and mapping them.
    private static readonly string[] MapSteps = ["returns", "place", "map"];
    /// <inheritdoc/>
    public GpuMappedRelease Unmap(ulong offset, ulong bytes) {
        ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
        GpuMappedChunks.RequireRange(bytes: bytes, offset: offset, sizeBytes: SizeBytes);
        ReturnCompleted();

        var (first, stop) = GpuMappedChunks.Inside(bytes: bytes, chunkBytes: ChunkBytes, chunkCount: m_chunks.Length, offset: offset, sizeBytes: SizeBytes);
        List<(int Chunk, DirectXTilePlacement Tiles)>? revoked = null;
        var released = 0UL;

        for (var chunk = first; (chunk < stop); chunk++) {
            if (m_chunks[chunk] is not { } tiles) { continue; }
            Pages.SetWritable(count: 1, firstPage: chunk, writable: false);
            m_chunks[chunk] = null;
            m_mapped -= tiles.Placement.Size;
            released += tiles.Placement.Size;
            (revoked ??= []).Add(item: (chunk, tiles));
        }

        return ((revoked is null) ? GpuMappedRelease.None : new GpuMappedRelease(bytes: released, release: () => Release(revoked: revoked)));
    }
    /// <inheritdoc/>
    public void Dispose() {
        if (m_disposed) { return; }
        // A queued update may still name the resource and its tiles' heaps: the release waits for it on the fence. A removed
        // device runs nothing further, so its tiles go back with it, and a loss's teardown disposes the buffer through here.
        // Any other failure propagates with the buffer still undisposed, so nothing is freed while the queue may use it.
        try {
            if ((m_returning.Count > 0) && (DirectXSharedFence.ReadCompletedValue(fence: ((ID3D12Fence*)m_fence)) < (m_nextFenceValue - 1UL))) {
                WaitForFence();
            }
        } catch (DeviceLostException) {
        }
        m_disposed = true;
        if (m_resource != 0) {
            // The one release door every buffer passes, so a clear descriptor keyed by the resource goes with it. The
            // resource is reserved, not placed or committed, so the door counts nothing for it.
            DirectXDeviceMemory.CountReleased(memory: null, resource: m_resource);
            _ = ((IUnknown*)m_resource)->Release();
            m_resource = 0;
        }
        // The owner disposes the buffer once nothing reads it; a released resource's tiles need no unmapping.
        for (var chunk = 0; (chunk < m_chunks.Length); chunk++) {
            if (m_chunks[chunk] is { } tiles) { m_arena.ReturnTiles(tiles: tiles); }
            m_chunks[chunk] = null;
        }
        m_returning.Release(completed: ulong.MaxValue, release: m_returnTiles);
        _ = ((IUnknown*)m_fence)->Release();
        m_mapped = 0UL;
    }

    // Blocks until the fence reaches the last value queued, through the one fence wait (DirectXCommandCalls.Wait, so a
    // removal ends it and a stall is logged). The event is the wait's alone and lives only as long as it.
    private void WaitForFence() {
        var fenceEvent = PInvoke.CreateEvent(
            bInitialState: false,
            bManualReset: false,
            lpEventAttributes: ((SECURITY_ATTRIBUTES*)null),
            lpName: default(PCWSTR)
        );

        if (fenceEvent.IsNull) {
            throw new DirectXException(
                operation: "CreateEventW",
                result: Marshal.GetHRForLastWin32Error()
            );
        }

        try {
            DirectXCommandCalls.Wait(
                calls: DirectXDeviceCommandCalls.Of(deviceContext: m_context),
                fence: ((ID3D12Fence*)m_fence),
                fenceEvent: fenceEvent,
                value: (m_nextFenceValue - 1UL)
            );
        } finally {
            _ = PInvoke.CloseHandle(hObject: fenceEvent);
        }
    }
    // The tiles of a chunk: ChunkTiles, or fewer for the last chunk of a reservation that is not a whole number of them.
    private uint TilesOf(int chunk) => Math.Min(val1: ChunkTiles, val2: (m_tiles - (((uint)chunk) * ChunkTiles)));
    // Releases revoked chunks once their readers have finished: queues their unmapping, in order after every submission
    // already made, and the fence signal after it, and returns their tiles once the fence reaches it, or once the queue is
    // drained behind a refused signal. A chunk mapped again
    // since its revocation holds new tiles, which the update that mapped them already took its old ones out of, so it
    // waits on the same signal. A disposed buffer's resource is gone, and a lost device's queue runs nothing, so their
    // tiles only go back.
    private void Release(List<(int Chunk, DirectXTilePlacement Tiles)> revoked) {
        if (m_disposed || (m_context.Device.Handle != m_device) || (((ID3D12Fence*)m_fence)->GetCompletedValue() == ulong.MaxValue)) {
            foreach (var (_, tiles) in revoked) { m_arena.ReturnTiles(tiles: tiles); }

            return;
        }

        var calls = DirectXDeviceCommandCalls.Of(deviceContext: m_context);
        var queue = ((ID3D12CommandQueue*)m_context.CommandQueueHandle);

        var firstTiles = new uint[revoked.Count];
        var tileCounts = new uint[revoked.Count];
        var runs = 0;

        foreach (var (chunk, _) in revoked) {
            if (m_chunks[chunk] is not null) { continue; }
            firstTiles[runs] = (((uint)chunk) * ChunkTiles);
            tileCounts[runs] = TilesOf(chunk: chunk);
            runs++;
        }
        calls.UpdateTileMappings(firstTiles: firstTiles.AsSpan(start: 0, length: runs), heap: null, heapFirstTiles: new uint[runs], queue: queue, resource: ((ID3D12Resource*)m_resource), tileCounts: tileCounts.AsSpan(start: 0, length: runs));
        // A refused signal hands out no value, so no fence value will prove the unmapping done: the queue is drained behind
        // it instead and the runs go back then. A removal is not drained; the device's teardown frees every heap.
        var value = DirectXCommandCalls.SignalNextOrDrain(
            calls: calls,
            drainQueue: static release => release.Buffer.ReturnDrained(revoked: release.Revoked),
            fence: ((ID3D12Fence*)m_fence),
            next: ref m_nextFenceValue,
            queue: queue,
            state: (Buffer: this, Revoked: revoked)
        );

        foreach (var (_, tiles) in revoked) { m_returning.Retire(after: value, item: tiles); }
        ReturnCompleted();
    }
    // Drains the queue behind a release whose signal was refused, then returns its runs and every run released earlier:
    // once the drain returns, the queue has executed every update that took them out of the buffer.
    private void ReturnDrained(List<(int Chunk, DirectXTilePlacement Tiles)> revoked) {
        m_context.WaitIdle();
        foreach (var (_, tiles) in revoked) { m_arena.ReturnTiles(tiles: tiles); }
        ReturnCompleted();
    }
    // Returns the released tile runs whose update the queue has executed. A removed device's fence reads UINT64_MAX: its
    // queue runs nothing more, so every run goes back, and the release a device loss's teardown makes never throws.
    private void ReturnCompleted() {
        if (m_returning.Count == 0) { return; }
        m_returning.Release(completed: ((ID3D12Fence*)m_fence)->GetCompletedValue(), release: m_returnTiles);
    }
}
