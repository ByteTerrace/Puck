using System.Runtime.Versioning;
using Puck.DirectX.Apis;
using Puck.DirectX.Interop;
using Puck.Maths;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.System.Com;

namespace Puck.DirectX;

/// <summary>A run of 64 KiB tiles a reserved buffer maps: its range in a tile heap and the name its family holds in the
/// device's memory counts (<see cref="DirectXHeapArena.PlaceTiles"/>).</summary>
/// <param name="Placement">The range in its heap.</param>
/// <param name="Name">The token of the name the range holds in the counts, or zero where nothing counts it.</param>
public readonly record struct DirectXTilePlacement(GpuMemoryPlacement<nint> Placement, long Name);

/// <summary>One tile update. The placing thread prepares the parallel arrays in the order the queue
/// consumes them, one resource region per heap range.</summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed class DirectXTileMapping {
    internal readonly nint Heap;
    internal readonly D3D12_TILED_RESOURCE_COORDINATE[] Coordinates;
    internal readonly D3D12_TILE_REGION_SIZE[] Sizes;
    internal readonly D3D12_TILE_RANGE_FLAGS[] Flags;
    internal readonly uint[] Starts;
    internal readonly uint[] Counts;

    internal DirectXTileMapping(nint heap, int count) {
        Heap = heap;
        Coordinates = new D3D12_TILED_RESOURCE_COORDINATE[count];
        Sizes = new D3D12_TILE_REGION_SIZE[count];
        Flags = new D3D12_TILE_RANGE_FLAGS[count];
        Starts = new uint[count];
        Counts = new uint[count];
        if (heap == 0) { Array.Fill(Flags, D3D12_TILE_RANGE_FLAGS.D3D12_TILE_RANGE_FLAG_NULL); }
    }
}

/// <summary>A reserved buffer backed by runs of 64 KiB tiles. The pack prepares one update per heap.
/// Only the submitter calls <c>UpdateTileMappings</c>. Releases follow those updates on the device timeline.</summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXGpuMappedBuffer : GpuMappedBuffer<DirectXTilePlacement, DirectXTileMapping> {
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
    // The arena identifies a device generation even if a replacement reused its native handle.
    private readonly DirectXHeapArena m_arena;
    private readonly string m_family;
    private readonly uint m_tiles;

    private DirectXGpuMappedBuffer(DirectXDeviceContext context, in DirectXDeviceHold hold, nint resource, ulong sizeBytes, string family)
        : base(resource, sizeBytes, (int)(ChunkTiles * TileBytes), context.TileMappings) {
        m_context = context;
        m_arena = hold.HeapArena;
        m_family = family;
        m_tiles = checked((uint)sizeBytes.CeilingDivide(divisor: TileBytes));
    }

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
    /// <summary>Returns the bytes one mapping of a reserved buffer on a device covers (<see cref="IGpuMappedBuffer.ChunkBytes"/>), or
    /// zero where the device creates none (<see cref="IsSupported"/>).</summary>
    /// <param name="context">The device context.</param>
    /// <returns>The bytes, or zero.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public static ulong ChunkBytesOn(DirectXDeviceContext context) => (IsSupported(context: context) ? (ChunkTiles * TileBytes) : 0UL);
    /// <inheritdoc/>
    public override ulong SpareBytes => m_arena.SpareTileBytes;
    /// <inheritdoc/>
    public override void EnsureRoom(ulong bytes) => m_arena.EnsureTileRoom(bytes: bytes, family: m_family);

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

        IDisposable? workspace = null;
        if (context.Memory is { } memory && !memory.TryReserveSparseWorkspace((nint)hold.Device, sizeBytes, out workspace)) {
            return null;
        }
        try {
            calls.CreateReservedResource(description: &description, initialState: DirectXGpuBufferFactory.DeviceLocalState, resource: &resource)
                .ThrowIfFailed(calls: calls, operation: "ID3D12Device::CreateReservedResource");

            // Verify the unit used by UpdateTileMappings on the native allocation.
            uint tiles = 0;
            hold.Device->GetResourceTiling(resource, &tiles, null, null, null, 0, null);
            if (tiles != sizeBytes.CeilingDivide(divisor: TileBytes)) { return null; }
            calls.Tag(key: ReservedKey, resource: resource, value: 1L)
                .ThrowIfFailed(calls: calls, operation: "ID3D12Object::SetPrivateData");
            context.Services.Naming.Name(handle: ((nint)resource), kind: GpuObjectKind.Buffer, name: in name);
            var mapped = new DirectXGpuMappedBuffer(context: context, family: name.MemoryFamily(), hold: in hold, resource: ((nint)resource), sizeBytes: sizeBytes) {
                AddressWorkspace = workspace,
            };
            resource = null;
            workspace = null;
            return mapped;
        } finally {
            if (resource != null) { calls.ReleaseResource(resource: resource); }
            workspace?.Dispose();
        }
    }

    /// <summary>Returns whether a buffer is a reserved buffer this type created: one that lies on no heap and is
    /// device-local.</summary>
    /// <param name="resource">The buffer's <c>ID3D12Resource</c>; not zero.</param>
    /// <returns><see langword="true"/> when the resource carries <see cref="ReservedKey"/>.</returns>
    public static bool IsReserved(nint resource) =>
        new DirectXDeviceCommandCalls(device: null).TryReadTag(key: ReservedKey, resource: ((ID3D12Resource*)resource), value: out _);
    /// <inheritdoc/>
    public override void Map(ulong offset, ulong bytes) {
        using var hold = m_context.HoldDevice();
        if (!ReferenceEquals(hold.HeapArena, m_arena)) {
            throw new DeviceLostException(message: "The Direct3D 12 device this mapped buffer was created on has been replaced.");
        }
        MapHeld(offset, bytes);
    }
    /// <inheritdoc/>
    protected override ulong BytesOf(int chunk) => Math.Min(ChunkTiles, m_tiles - ((uint)chunk * ChunkTiles)) * TileBytes;
    /// <inheritdoc/>
    protected override DirectXTilePlacement Place(ulong bytes) => m_arena.PlaceTiles(bytes: bytes, family: m_family);
    /// <inheritdoc/>
    protected override void Return(DirectXTilePlacement placement) => m_arena.ReturnTiles(tiles: placement);
    /// <inheritdoc/>
    public override GpuPagePacking Compact(GpuPageWorkspace? workspace) {
        using var hold = m_context.HoldDevice();
        if (!ReferenceEquals(hold.HeapArena, m_arena)) {
            throw new DeviceLostException("The Direct3D 12 mapped buffer belongs to a retired device.");
        }
        return base.Compact(workspace);
    }
    /// <inheritdoc/>
    protected override GpuPagePacking ReserveHoles(ReadOnlySpan<DirectXTilePlacement?> pages, List<GpuPageMove<DirectXTilePlacement>> moves) =>
        m_arena.ReserveHoles(pages, moves);
    /// <inheritdoc/>
    protected override (DirectXTilePlacement Retiring, DirectXTilePlacement Active) Transfer(DirectXTilePlacement old, DirectXTilePlacement destination) {
        m_arena.Transfer(old, destination);
        return (old with { Name = 0L }, destination with { Name = old.Name });
    }
    /// <inheritdoc/>
    protected override DirectXTileMapping[] Prepare(List<(int Chunk, DirectXTilePlacement Backing)> runs, bool unbind) {
        // Only disjoint chunks of this one change can be grouped. Later changes may rebind the same addresses.
        if (!unbind) { runs.Sort(static (a, b) => a.Backing.Placement.Native.CompareTo(b.Backing.Placement.Native)); }
        List<DirectXTileMapping> updates = [];
        for (var start = 0; start < runs.Count;) {
            var heap = unbind ? 0 : runs[start].Backing.Placement.Native;
            var end = start + 1;
            while (end < runs.Count && (unbind || runs[end].Backing.Placement.Native == heap)) { end++; }
            var update = new DirectXTileMapping(heap, end - start);
            for (var index = start; index < end; index++) {
                var (chunk, tiles) = runs[index];
                var run = index - start;
                var count = (uint)(BytesOf(chunk) / TileBytes);
                update.Coordinates[run] = new() { X = (uint)chunk * ChunkTiles };
                update.Sizes[run] = new() { NumTiles = count };
                update.Counts[run] = count;
                update.Starts[run] = (uint)(tiles.Placement.Offset / TileBytes);
            }
            updates.Add(update);
            start = end;
        }
        return [.. updates];
    }
    /// <inheritdoc/>
    protected override void Destroy(nint buffer) {
        DirectXDeviceMemory.CountReleased(memory: null, resource: buffer);
        _ = ((IUnknown*)buffer)->Release();
    }
}
