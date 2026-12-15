using Puck.Abstractions;
using Puck.Maths;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;

namespace Puck.Vulkan;

/// <summary>A run of pages a sparse buffer binds: its range in a page block and the name its family holds in the device's
/// memory counts (<see cref="VulkanMemoryArena.PlacePages"/>).</summary>
/// <param name="Placement">The range in its block.</param>
/// <param name="Name">The token of the name the range holds in the counts, or zero where nothing counts it.</param>
public readonly record struct VulkanPagePlacement(GpuMemoryPlacement<(nint Memory, nint Mapped)> Placement, long Name);

/// <summary>
/// Implements <see cref="IGpuMappedBuffer"/> on Vulkan: a sparse buffer (<c>VK_BUFFER_CREATE_SPARSE_BINDING_BIT</c> with
/// <c>VK_BUFFER_CREATE_SPARSE_RESIDENCY_BIT</c>, so it may stand partly bound) whose address range is bound a chunk at a
/// time (<see cref="MappingBytes"/>) to runs of the device's page blocks (<see cref="VulkanMemoryArena.PlacePages"/>),
/// through <see cref="VulkanLogicalDevice.SparseBindings"/>. The submitter joins each set of binds back to the
/// graphics queue before admitting commands recorded against the new pages.
/// </summary>
public sealed unsafe class VulkanGpuMappedBuffer : GpuMappedBuffer<VulkanPagePlacement, VkSparseMemoryBind> {
    /// <summary>The bytes one mapping covers: 1 MiB, the chunk a Direct3D 12 reserved buffer maps, so a region's
    /// placements cover the same chunks on either backend. A device whose sparse page size does not divide it creates no
    /// mapped buffer (<see cref="TryCreate"/>).</summary>
    public const ulong MappingBytes = (1UL << 20);

    // VK_BUFFER_CREATE_SPARSE_BINDING_BIT and VK_BUFFER_CREATE_SPARSE_RESIDENCY_BIT (vulkan_core.h, SDK 1.4.363).
    private const uint BufferCreateSparseBinding = 0x00000001;
    private const uint BufferCreateSparseResidency = 0x00000002;
    private const uint MemoryPropertyDeviceLocalBit = 0x00000001;
    private const uint SharingModeExclusive = 0;
    private const uint StructureTypeBufferCreateInfo = 12;

    private readonly VulkanLogicalDevice m_device;
    private readonly VulkanMemoryArena m_arena;
    private readonly string m_family;
    private readonly ulong m_alignment;
    private readonly ulong m_reservedBytes;
    private readonly uint m_memoryType;
    /// <summary>Native bytes per sparse page, queried from this buffer's memory requirements.</summary>
    public ulong PageBytes => m_alignment;

    private VulkanGpuMappedBuffer(VulkanLogicalDevice device, nint buffer, ulong sizeBytes, ulong reservedBytes, ulong alignment, uint memoryType, string family)
        : base(buffer, sizeBytes, (int)MappingBytes, device.SparseBindings!) {
        m_device = device;
        m_arena = device.Commands.Arena;
        m_family = family;
        m_alignment = alignment;
        m_memoryType = memoryType;
        m_reservedBytes = reservedBytes;
    }

    /// <inheritdoc/>
    public override ulong SpareBytes => m_arena.SparePageBytes(memoryTypeIndex: m_memoryType);
    /// <inheritdoc/>
    public override void EnsureRoom(ulong bytes) => m_arena.EnsurePageRoom(bytes: bytes, family: m_family, memoryTypeIndex: m_memoryType);

    /// <summary>Returns the bytes one mapping of a sparse buffer on a device covers (<see cref="IGpuMappedBuffer.ChunkBytes"/>), or zero
    /// where the device enabled no sparse buffers.</summary>
    /// <param name="device">The logical device.</param>
    /// <returns>The bytes, or zero.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> is <see langword="null"/>.</exception>
    public static ulong ChunkBytesOn(VulkanLogicalDevice device) {
        ArgumentNullException.ThrowIfNull(argument: device);

        return (device.SparseBuffersEnabled ? MappingBytes : 0UL);
    }
    /// <summary>Creates a sparse buffer with no chunk bound, where the device enabled sparse buffers with a binding
    /// queue, has the address space for it beside its other sparse buffers, binds storage views as long as the buffer,
    /// and pages its sparse buffers at a size that divides <see cref="MappingBytes"/>.</summary>
    /// <param name="device">The device context it is created on.</param>
    /// <param name="sizeBytes">The bytes of address range to reserve; not zero.</param>
    /// <param name="usage">The usages, as <see cref="VulkanGpuBufferFactory.ToVkBufferUsage"/> maps them.</param>
    /// <param name="name">The buffer's debug name, whose family names every page run it binds.</param>
    /// <param name="naming">The naming the buffer is handed to.</param>
    /// <returns>The buffer, owned by the caller, or <see langword="null"/> where the device creates none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> or <paramref name="naming"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="VulkanException">The creation failed.</exception>
    public static VulkanGpuMappedBuffer? TryCreate(IVulkanDeviceContext device, ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name, GpuObjectNaming naming) {
        ArgumentNullException.ThrowIfNull(argument: device);
        ArgumentNullException.ThrowIfNull(argument: naming);
        GpuBufferUsages.Validate(sizeBytes: sizeBytes, usage: usage);

        var logical = device.LogicalDevice;
        var commands = logical.Commands;
        // Every chunk is a whole mapping, so the reservation is rounded up to one; the buffer's stated size stays the
        // one asked for, which its views and its page authority span.
        var reserved = (sizeBytes.CeilingDivide(divisor: MappingBytes) * MappingBytes);

        // A storage view spans the buffer whole, so a buffer past the view a kernel can size is refused; a region asks
        // for no more (GpuRegion.MostBytes).
        if (!logical.SparseBuffersEnabled || (sizeBytes > logical.MaxStorageBufferBytes) || !logical.TryReserveSparseAddress(bytes: reserved)) { return null; }

        var buffer = ((nint)0);
        IDisposable? workspace = null;

        try {
            if (commands.Memory is { } memory && !memory.TryReserveSparseWorkspace(commands.Handle, reserved, out workspace)) {
                logical.ReleaseSparseAddress(bytes: reserved);
                return null;
            }
            var createInfo = new VkBufferCreateInfo {
                Flags = (BufferCreateSparseBinding | BufferCreateSparseResidency),
                SType = StructureTypeBufferCreateInfo,
                SharingMode = SharingModeExclusive,
                Size = reserved,
                Usage = VulkanGpuBufferFactory.ToVkBufferUsage(usage: usage),
            };

            commands.CreateBuffer(commands.Handle, in createInfo, 0, out buffer).ThrowIfFailed(device: commands, operation: "vkCreateBuffer(sparse)");
            if (buffer == 0) { throw new InvalidOperationException(message: "vkCreateBuffer returned success without a valid handle for a sparse buffer."); }
            commands.GetBufferMemoryRequirements(commands.Handle, buffer, out var requirements);
            // The page size is the buffer's own alignment, never the storage-buffer view alignment. A page that does not
            // divide a mapping would leave a chunk's bind unaligned, so such a device keeps contiguous buffers.
            if ((requirements.Alignment == 0UL) || ((MappingBytes % requirements.Alignment) != 0UL)) {
                commands.Destroy(destroy: commands.DestroyBuffer, handle: buffer);
                logical.ReleaseSparseAddress(bytes: reserved);
                EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[backing] sparse buffers unused: a page of {requirements.Alignment} bytes does not divide the {MappingBytes}-byte mapping");

                return null;
            }
            device.Instance.Commands.GetPhysicalDeviceMemoryProperties(logical.PhysicalDevice.Handle, out var memoryProperties);

            var memoryType = VulkanMemoryTypes.FindIndex(
                memoryProperties: in memoryProperties,
                memoryTypeBits: requirements.MemoryTypeBits,
                preferredProperties: MemoryPropertyDeviceLocalBit,
                requireProperties: true,
                resourceDescription: "a sparse buffer"
            );

            naming.Name(handle: buffer, kind: GpuObjectKind.Buffer, name: in name);

            var mapped = new VulkanGpuMappedBuffer(alignment: requirements.Alignment, buffer: buffer, device: logical, family: name.MemoryFamily(), memoryType: memoryType, reservedBytes: reserved, sizeBytes: sizeBytes) {
                AddressWorkspace = workspace,
            };
            workspace = null;
            return mapped;
        } catch {
            commands.Destroy(destroy: commands.DestroyBuffer, handle: buffer);
            logical.ReleaseSparseAddress(bytes: reserved);

            throw;
        } finally {
            workspace?.Dispose();
        }
    }
    /// <inheritdoc/>
    /// <exception cref="DeviceLostException">The buffer's device is being destroyed.</exception>
    public override void Map(ulong offset, ulong bytes) {
        using var hold = m_device.Hold();
        MapHeld(offset, bytes);
    }
    /// <inheritdoc/>
    protected override VulkanPagePlacement Place(ulong bytes) =>
        m_arena.PlacePages(alignment: m_alignment, bytes: bytes, family: m_family, memoryTypeIndex: m_memoryType);
    /// <inheritdoc/>
    protected override void Return(VulkanPagePlacement placement) => m_arena.ReturnPages(placement);
    /// <inheritdoc/>
    public override GpuPagePacking Compact(GpuPageWorkspace? workspace) {
        using var hold = m_device.Hold();
        return base.Compact(workspace);
    }
    /// <inheritdoc/>
    protected override GpuPagePacking ReserveHoles(ReadOnlySpan<VulkanPagePlacement?> pages, List<GpuPageMove<VulkanPagePlacement>> moves) =>
        m_arena.ReserveHoles(pages, m_alignment, moves);
    /// <inheritdoc/>
    protected override (VulkanPagePlacement Retiring, VulkanPagePlacement Active) Transfer(VulkanPagePlacement old, VulkanPagePlacement destination) {
        m_arena.Transfer(old, destination);
        return (old with { Name = 0L }, destination with { Name = old.Name });
    }
    /// <inheritdoc/>
    protected override VkSparseMemoryBind[] Prepare(List<(int Chunk, VulkanPagePlacement Backing)> runs, bool unbind) {
        var binds = new VkSparseMemoryBind[runs.Count];
        for (var index = 0; index < binds.Length; index++) {
            var (chunk, pages) = runs[index];
            binds[index] = new VkSparseMemoryBind {
                Memory = unbind ? 0 : pages.Placement.Native.Memory,
                MemoryOffset = unbind ? 0UL : pages.Placement.Offset,
                ResourceOffset = (ulong)chunk * MappingBytes,
                Size = MappingBytes,
            };
        }
        return binds;
    }
    /// <inheritdoc/>
    protected override bool KeepMappings => m_device.Commands.IsKept;

    /// <inheritdoc/>
    protected override void Destroy(nint buffer) {
        m_device.Commands.Destroy(destroy: m_device.Commands.DestroyBuffer, handle: buffer);
        m_device.ReleaseSparseAddress(bytes: m_reservedBytes);
    }
}
