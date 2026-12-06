using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interop;

namespace Puck.Vulkan;

/// <summary>
/// The device memory one device sub-allocates its buffers and offscreen images from: a
/// <see cref="GpuMemoryPool{TKey, TBlock}"/> of blocks of <see cref="BlockBytes"/> per memory type, role and resource kind
/// (buffers and images apart, so no block mixes linear and optimal resources within the buffer-image granularity), each
/// resource bound at an offset aligned as its requirements ask. The pool's policy decides which block a resource takes and
/// when a block goes. A block holding host-visible memory is mapped once for its life, and a resource's mapping is the
/// block's at its offset. The device's memory counts (<see cref="GpuDeviceMemoryWork"/>) count blocks, the memory the
/// device actually holds. A block is the arena's alone to free (<see cref="Owns"/>), exactly once: when the pool lets it
/// go (a resource's own block as its resource leaves it, a shared one once idle or trimmed), or by
/// <see cref="FreeAll"/>, which unmaps and frees every block left as the device is torn down, whatever
/// resources are still bound to it (a device loss leaves them so; freeing memory a lost device's resources are bound to is
/// valid), and retires the arena, which then binds and maps nothing. Thread-safe.
/// <para>A sparse buffer's pages (<see cref="PlacePages"/>, <see cref="VulkanGpuMappedBuffer"/>) come from blocks of
/// their own, of <see cref="PageBlockBytes"/> each, kept apart from bound resources so that a resource that never moves
/// cannot pin a block whose pages a shrinking buffer gives back. What such a buffer lets go of while the device may
/// still bind or read it (its pages, and the buffer itself) waits in the arena's sparse retirement
/// (<see cref="RetireSparse"/>), released once the device's timeline passes the value it was retired behind, and at
/// the latest by <see cref="FreeAll"/>.</para>
/// </summary>
public sealed unsafe class VulkanMemoryArena {
    /// <summary>The bytes of a shared block.</summary>
    public const ulong BlockBytes = (64UL << 20);
    /// <summary>The name a host-visible block's view is listed under in <see cref="HostMappedViews"/>.</summary>
    public const string MappedBlockName = "vulkan-arena-block";
    /// <summary>The bytes of a block kept for a sparse buffer's pages (<see cref="PlacePages"/>): a few of a mapped
    /// buffer's chunks, so a block empties, and is freed once idle, once those few are unbound. A buffer gives chunks back
    /// scattered across the blocks that backed them, and a block holding many chunks strands most of what a shrink
    /// returns.</summary>
    public const ulong PageBlockBytes = (4UL << 20);

    private const uint StructureTypeMemoryAllocateInfo = 5;
    // VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_FLAGS_INFO and VK_MEMORY_ALLOCATE_DEVICE_ADDRESS_BIT (vulkan_core.h, SDK 1.4.363).
    private const uint StructureTypeMemoryAllocateFlagsInfo = 1000060000;
    private const uint MemoryAllocateDeviceAddress = 0x2;
    // VK_STRUCTURE_TYPE_MEMORY_PRIORITY_ALLOCATE_INFO_EXT (vulkan_core.h, SDK 1.4.363) and the priority of a block of
    // GpuResidencyPriority.High, the top of the extension's zero to one range.
    private const uint StructureTypeMemoryPriorityAllocateInfo = 1000238001;
    private const float HighAllocationPriority = 1f;

    private readonly VulkanDeviceCommands m_device;

    // Guards the slices, the blocks' handles, the sparse retirement and whether the arena retired. It is never held across a
    // call into a pool: a pool's callbacks (a block's allocation and free, a placement's bind) take it for their own writes
    // while the pool's lock, or none, is held, so the one lock order is a pool's lock, then this gate, and a block
    // allocation, which runs off the pool's lock and may run on the provisioning thread, holds up no bind or release.
    private readonly Lock m_gate = new();
    private bool m_retired;

    // What keeps blocks apart: the memory type, the role, buffers from images, and the allocation priority every resource in
    // the block was created at, which the block's allocation carries.
    private readonly record struct BlockKey(uint Type, GpuMemoryRole Role, bool Image, GpuResidencyPriority Priority);

    private readonly GpuMemoryPool<BlockKey, (nint Memory, nint Mapped)> m_pool;
    // The blocks kept for sparse buffers' pages, of PageBlockBytes each.
    private readonly GpuMemoryPool<BlockKey, (nint Memory, nint Mapped)> m_pages;
    // What sparse buffers let go of behind a binding the queue has yet to run (RetireSparse), by the device timeline's
    // value, and what could not be given a value because the timeline no longer certifies any, which only FreeAll
    // releases. Under the gate.
    private readonly GpuRetirementQueue<Action> m_sparseRetiring = new();
    private readonly List<Action> m_sparseStranded = [];

    // Each bound resource's placement and the name its family holds in the device's counts, by its handle and whether it
    // is an image: a buffer and an image may share a handle value, as a layer that wraps handles (RenderDoc) hands them
    // out.
    private readonly Dictionary<(nint Resource, bool Image), (GpuMemoryPlacement<(nint Memory, nint Mapped)> Placement, long Name)> m_slices = [];
    // The memory of every block the arena holds, and once retired of every block it freed as it retired: no other
    // allocation reuses a retired arena's handles, since its device is being destroyed.
    private readonly HashSet<nint> m_blocks = [];

    /// <summary>Initializes a new instance of the <see cref="VulkanMemoryArena"/> class.</summary>
    /// <param name="device">The device whose memory it allocates; a block the provisioning thread allocates holds its
    /// creations gate (<see cref="VulkanDeviceCommands.Creations"/>), which the device's destruction closes before it
    /// frees the arena.</param>
    public VulkanMemoryArena(VulkanDeviceCommands device) {
        m_device = device;
        m_pool = new(admit: Admit, allocate: Allocate, blockBytes: BlockBytes, device: device.Creations, free: Free);
        m_pages = new(admit: Admit, allocate: Allocate, blockBytes: PageBlockBytes, device: device.Creations, free: Free);
        if (m_device.Memory is not null) { m_device.Memory.TrimRequested += Trim; }
    }

    /// <summary>Gets the blocks the arena holds now.</summary>
    public int Blocks => (m_pool.Blocks + m_pages.Blocks);

    // The page blocks of one memory type: device-local buffer memory, which no host mapping reaches.
    private static BlockKey PageKey(uint memoryTypeIndex) => new(Type: memoryTypeIndex, Role: GpuMemoryRole.DeviceLocal, Image: false, Priority: GpuResidencyPriority.Normal);

    /// <summary>Gets the bytes of the blocks kept for pages of a memory type that no run of pages holds: device memory
    /// the arena already holds, which only <see cref="PlacePages"/> takes. A block is freed only once every run in it is
    /// returned, so pages returned from many blocks leave this room behind them.</summary>
    /// <param name="memoryTypeIndex">The memory type.</param>
    /// <returns>The bytes.</returns>
    public ulong SparePageBytes(uint memoryTypeIndex) => m_pages.FreeBytes(key: PageKey(memoryTypeIndex: memoryTypeIndex));
    /// <summary>Makes sure the blocks kept for pages of a memory type hold <paramref name="bytes"/> unplaced before a
    /// sparse buffer places a burst of runs, on a thread that defers block creation
    /// (<see cref="GpuMemoryProvisioning.Defer"/>): when they do not, the blocks the shortfall needs are made on the
    /// provisioning thread and the burst is refused as deferred (<see cref="GpuMemoryPool{TKey, TBlock}.EnsureRoom"/>).
    /// On any other thread it does nothing.</summary>
    /// <param name="bytes">The bytes of the runs the burst places.</param>
    /// <param name="memoryTypeIndex">The memory type the buffer binds.</param>
    /// <param name="family">The family the runs are named to, whose reservation pays for a block the burst makes.</param>
    /// <exception cref="GpuMemoryRefusedException">The room is being made, or the last block made for pages was
    /// refused.</exception>
    /// <exception cref="ObjectDisposedException">The arena was retired (<see cref="FreeAll"/>).</exception>
    public void EnsurePageRoom(ulong bytes, uint memoryTypeIndex, string family) => m_pages.EnsureRoom(bytes: bytes, key: PageKey(memoryTypeIndex: memoryTypeIndex), payer: family);
    /// <summary>Places a run of pages a sparse buffer binds (<see cref="VulkanGpuMappedBuffer"/>): a range of a
    /// device-local block kept for pages alone, admitted and counted as any block is, and named to the family in the
    /// counts. The caller binds it and gives it back through <see cref="ReturnPages"/> once no queue binds or reads
    /// it.</summary>
    /// <param name="bytes">The run's bytes; a whole number of the buffer's pages, at most half of
    /// <see cref="PageBlockBytes"/> to share a block.</param>
    /// <param name="alignment">The buffer's page size, which the run's offset in its block is a multiple of.</param>
    /// <param name="memoryTypeIndex">The memory type the buffer binds.</param>
    /// <param name="family">The family the run is named to in the counts (<see cref="GpuObjectName.MemoryFamily"/>),
    /// whose reservation pays for a block the run makes.</param>
    /// <returns>The run's placement: its block's memory and its offset.</returns>
    /// <exception cref="GpuMemoryRefusedException">The account or the device refused a new block; nothing was placed.</exception>
    /// <exception cref="ObjectDisposedException">The arena was retired (<see cref="FreeAll"/>).</exception>
    public VulkanPagePlacement PlacePages(ulong bytes, ulong alignment, uint memoryTypeIndex, string family) =>
        m_pages.Place(alignment: alignment, key: PageKey(memoryTypeIndex: memoryTypeIndex), payer: family, size: bytes, bind: placement => new VulkanPagePlacement(
            Name: (m_device.Memory?.CountPlaced(allocation: placement.Native.Memory, bytes: checked((long)placement.Size), device: m_device.Handle, family: family) ?? 0L),
            Placement: placement
        ));
    /// <summary>Gives back a run of pages <see cref="PlacePages"/> placed, once no queue binds or reads it: its name
    /// leaves the counts and its range returns to its block, which the pool keeps for reuse until it has stood empty for
    /// <see cref="GpuMemoryPool{TKey, TBlock}.IdleSeconds"/>. A retired arena takes nothing back.</summary>
    /// <param name="pages">The run's placement.</param>
    public void ReturnPages(VulkanPagePlacement pages) {
        if (pages.Name != 0) { _ = m_device.Memory?.CountUnplaced(token: pages.Name); }
        m_pages.Return(placement: pages.Placement);
    }
    /// <summary>Holds what a sparse buffer let go of until the device's timeline passes a value: the pages a binding
    /// took out of the buffer, or the buffer itself. Called by the device's sparse issue
    /// (<see cref="VulkanLogicalDevice.QueueSparse"/>), with values in the order the timeline gave them.</summary>
    /// <param name="after">The timeline value the release waits for, or <see langword="null"/> when the timeline could
    /// give none (a binding of unknown outcome, a lost device): the release then runs at <see cref="FreeAll"/>.</param>
    /// <param name="release">What releases it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="release"/> is <see langword="null"/>.</exception>
    public void RetireSparse(ulong? after, Action release) {
        ArgumentNullException.ThrowIfNull(argument: release);

        lock (m_gate) {
            if (after is { } value) { m_sparseRetiring.Retire(after: value, item: release); } else { m_sparseStranded.Add(item: release); }
        }
    }
    /// <summary>Gets whether <see cref="RetireSparse"/> holds anything behind a timeline value, which
    /// <see cref="ReleaseSparse"/> then releases once the timeline passes it.</summary>
    public bool HoldsSparseRetirements {
        get {
            lock (m_gate) { return (m_sparseRetiring.Count > 0); }
        }
    }
    /// <summary>Releases what <see cref="RetireSparse"/> holds behind values the device's timeline has passed. Called by
    /// the device's sparse issue, which passes it the timeline's completed value.</summary>
    /// <param name="completed">The timeline's completed value.</param>
    public void ReleaseSparse(ulong completed) {
        List<Action>? ready = null;

        lock (m_gate) { m_sparseRetiring.Release(completed: completed, release: item => (ready ??= []).Add(item: item)); }
        // Outside the gate: a release returns pages to their pool, which is never called under the gate.
        foreach (var release in (ready ?? [])) { release(); }
    }

    /// <summary>Binds a buffer or an image to memory of a type: at an offset of a block with room, or of a new block.</summary>
    /// <param name="resource">The buffer or image, created unbound.</param>
    /// <param name="image">Whether it is an image.</param>
    /// <param name="requirements">Its memory requirements.</param>
    /// <param name="memoryTypeIndex">The memory type it binds to.</param>
    /// <param name="role">What its memory is for, which decides whether the block is counted and mapped.</param>
    /// <param name="family">The family its placement is named to in the device's counts
    /// (<see cref="GpuObjectName.MemoryFamily"/>).</param>
    /// <returns>The block's memory, which the resource's handles name.</returns>
    /// <exception cref="ObjectDisposedException">The arena was retired (<see cref="FreeAll"/>).</exception>
    /// <exception cref="VulkanException">The block's allocation, mapping or the resource's binding failed.</exception>
    /// <exception cref="InvalidOperationException">The arena holds a binding of this handle already.</exception>
    public nint Bind(nint resource, bool image, in VkMemoryRequirements requirements, uint memoryTypeIndex, GpuMemoryRole role, string family) {
        var alignment = requirements.Alignment;
        var size = requirements.Size;
        var key = new BlockKey(Type: memoryTypeIndex, Role: role, Image: image, Priority: ((m_device.MemoryPriorityEnabled && (role == GpuMemoryRole.DeviceLocal)) ? (m_device.Memory?.Priorities.Of(family: family) ?? GpuResidencyPriority.Normal) : GpuResidencyPriority.Normal));

        // The bind and its record run inside the pool's lock: a throw from either gives the range back.
        return m_pool.Place(alignment: alignment, key: key, payer: family, size: size, bind: placement => {
            lock (m_gate) {
                // A handle still recorded is one whose release never came; binding over it would orphan its range.
                if (m_slices.ContainsKey(key: (resource, image))) {
                    throw new InvalidOperationException(message: $"The {(image ? "image" : "buffer")} 0x{resource:X} is bound already; a handle is bound once until its release.");
                }
                (image ? m_device.BindImageMemory : m_device.BindBufferMemory)(
                    m_device.Handle,
                    resource,
                    placement.Native.Memory,
                    placement.Offset
                ).ThrowIfFailed(device: m_device, operation: (image ? "vkBindImageMemory" : "vkBindBufferMemory"));
                m_slices.Add(key: (resource, image), value: (placement, (m_device.Memory?.CountPlaced(allocation: placement.Native.Memory, bytes: checked((long)placement.Size), device: m_device.Handle, family: family) ?? 0L)));

                return placement.Native.Memory;
            }
        });
    }
    /// <summary>Returns the memory a resource the arena bound held, once the resource is destroyed.</summary>
    /// <param name="resource">The buffer or image.</param>
    /// <param name="image">Whether it is an image.</param>
    /// <returns>Whether the arena bound it; one it did not still owns its memory.</returns>
    public bool Release(nint resource, bool image) {
        (GpuMemoryPlacement<(nint Memory, nint Mapped)> Placement, long Name) slice;

        lock (m_gate) {
            if (!m_slices.Remove(key: (resource, image), value: out slice)) {
                return false;
            }
        }
        if (slice.Name != 0) { _ = m_device.Memory?.CountUnplaced(token: slice.Name); }
        m_pool.Return(placement: slice.Placement);

        return true;
    }
    /// <summary>Returns where a host-visible resource the arena bound is mapped: its block's mapping at its offset.</summary>
    /// <param name="resource">The buffer.</param>
    /// <param name="pointer">The mapping, or zero.</param>
    /// <returns>Whether the arena bound the resource to mapped memory.</returns>
    public bool TryMapped(nint resource, out nint pointer) {
        lock (m_gate) {
            if (!m_retired && m_slices.TryGetValue(key: (resource, false), value: out var slice) && (slice.Placement.Native.Mapped != 0)) {
                pointer = (slice.Placement.Native.Mapped + ((nint)slice.Placement.Offset));
                return true;
            }
        }
        pointer = 0;

        return false;
    }
    /// <summary>Gets whether a memory handle is one of the arena's blocks, which only the arena frees, maps and
    /// unmaps; a retired arena still owns the blocks it freed as it retired.</summary>
    /// <param name="memory">The memory handle.</param>
    /// <returns>Whether it is one of the arena's blocks.</returns>
    public bool Owns(nint memory) {
        lock (m_gate) {
            return m_blocks.Contains(item: memory);
        }
    }
    /// <summary>Unmaps and frees every block once, as the device is torn down, and retires the arena. A second call
    /// does nothing.</summary>
    public void FreeAll() {
        List<Action> held = [];

        lock (m_gate) {
            // Everything a sparse buffer still waits to let go of goes now: the device runs nothing more.
            m_sparseRetiring.Release(completed: ulong.MaxValue, release: held.Add);
            held.AddRange(collection: m_sparseStranded);
            m_sparseStranded.Clear();
        }
        foreach (var release in held) { release(); }
        // Retired before any block is freed, so TryMapped hands out no pointer into a block being freed.
        lock (m_gate) { m_retired = true; }
        _ = m_pages.FreeAll();
        if (m_pool.FreeAll()) {
            lock (m_gate) { m_slices.Clear(); }
        }
        if (m_device.Memory is not null) { m_device.Memory.TrimRequested -= Trim; }
    }
    /// <summary>Releases empty blocks and marks held blocks for release after their last fenced placement returns.</summary>
    public void Trim() {
        m_pool.Trim();
        m_pages.Trim();
    }

    // Asks the ledger for a block at its size, allocates it, counts it, and maps it for its life when its memory is
    // host-visible. A block the account or the device refuses is never allocated, and its grant is handed back.
    // Asks the ledger for a block's bytes, on the placing thread.
    private GpuMemoryGrant? Admit(GpuMemoryBlockRequest<BlockKey> request) =>
        m_device.AdmitMemory(bytes: request.Bytes, family: null, memoryTypeIndex: request.Key.Type, payer: request.Payer, payerBytes: request.PayerBytes, role: request.Key.Role);
    // Allocates an admitted block, mapping a host-visible one, on the placing thread or the provisioning thread.
    private (nint Memory, nint Mapped) Allocate(GpuMemoryBlockRequest<BlockKey> request, GpuMemoryGrant? grant) {
        var key = request.Key;
        var bytes = request.Bytes;
        var role = key.Role;
        // A device created with ray queries reads a build's inputs and writes its structures by device address, which
        // only memory allocated with one has; every block carries one there, so any buffer may be addressed.
        var flags = new VkMemoryAllocateFlagsInfo {
            Flags = MemoryAllocateDeviceAddress,
            SType = StructureTypeMemoryAllocateFlagsInfo,
        };
        var chain = ((m_device.Rays is not null) ? ((nint)(&flags)) : 0);
        // A block of marked memory carries the high priority, above the one half an allocation without it has; the key
        // names High only where the device was created with the extension (Bind).
        var priority = new VkMemoryPriorityAllocateInfoExt {
            PNext = chain,
            Priority = HighAllocationPriority,
            SType = StructureTypeMemoryPriorityAllocateInfo,
        };
        var allocateInfo = new VkMemoryAllocateInfo {
            AllocationSize = bytes,
            MemoryTypeIndex = key.Type,
            PNext = ((key.Priority == GpuResidencyPriority.High) ? ((nint)(&priority)) : chain),
            SType = StructureTypeMemoryAllocateInfo,
        };
        var memory = m_device.AllocateAdmitted(allocateInfo: in allocateInfo, grant: grant);

        if (key.Priority == GpuResidencyPriority.High) { m_device.Memory?.CountPrioritized(bytes: checked((long)bytes)); }

        var mapped = ((nint)0);

        if (role is GpuMemoryRole.HostVisible or GpuMemoryRole.HostVisibleDeviceLocal) {
            try {
                m_device.MapMemory(
                    m_device.Handle,
                    memory,
                    0,
                    ((nuint)bytes),
                    0,
                    out mapped
                ).ThrowIfFailed(device: m_device, operation: "vkMapMemory");
            } catch {
                m_device.Destroy(destroy: m_device.FreeMemory, handle: memory);
                throw;
            }
            // A block holds many families' resources, so its view is named as the block the ledger counts.
            HostMappedViews.Add(address: mapped, bytes: checked((long)bytes), key: memory, name: MappedBlockName);
        }

        lock (m_gate) { _ = m_blocks.Add(item: memory); }

        return (memory, mapped);
    }
    // Unmaps and frees a block, counting its release; a block a release frees is forgotten, since a later allocation may
    // reuse its handle, while one the arena's retirement frees stays owned.
    private void Free((nint Memory, nint Mapped) block, bool retiring) {
        if (!retiring) {
            lock (m_gate) { _ = m_blocks.Remove(item: block.Memory); }
        }
        if (block.Mapped != 0) {
            HostMappedViews.Remove(key: block.Memory);
            m_device.UnmapMemory(m_device.Handle, block.Memory);
        }
        m_device.Destroy(destroy: m_device.FreeMemory, handle: block.Memory);
    }
}
