using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan;

/// <summary>
/// The native implementation of <see cref="IVulkanBufferApi"/>: exclusive buffer creation with its requirements query,
/// memory-type selection, allocation and bind, host mapping, and the matching destroy, through the device's command table.
/// </summary>
public sealed unsafe class VulkanNativeBufferApi : IVulkanBufferApi {
    // The name a buffer's own memory, mapped apart from any arena block, is listed under in HostMappedViews.
    private const string DedicatedName = "vulkan-dedicated-buffer";
    private const uint MemoryPropertyDeviceLocalBit = 0x00000001;
    private const uint MemoryPropertyHostCoherentBit = 0x00000004;
    private const uint MemoryPropertyHostCachedBit = 0x00000008;
    private const uint MemoryPropertyHostVisibleBit = 0x00000002;
    private const uint SharingModeExclusive = 0;
    private const uint StructureTypeBufferCreateInfo = 12;

    /// <summary>Returns the <c>VkMemoryPropertyFlagBits</c> a memory type must carry for <paramref name="memory"/>,
    /// whether a type without them fails the creation rather than falling back to the first permitted type, and the
    /// role the allocation is counted by, which the memory type the driver chooses never changes.</summary>
    /// <param name="memory">The memory a buffer is allocated from.</param>
    /// <returns>The preferred properties, whether they are required, and the allocation's role.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="memory"/> is not a defined value.</exception>
    public static (uint PreferredProperties, bool RequireProperties, GpuMemoryRole Role) MemoryProperties(VulkanBufferMemory memory) => memory switch {
        VulkanBufferMemory.HostCoherent => (MemoryPropertyHostVisibleBit | MemoryPropertyHostCoherentBit, true, GpuMemoryRole.HostVisible),
        VulkanBufferMemory.HostCoherentDeviceLocal => (MemoryPropertyDeviceLocalBit | MemoryPropertyHostVisibleBit | MemoryPropertyHostCoherentBit, true, GpuMemoryRole.HostVisibleDeviceLocal),
        VulkanBufferMemory.DeviceLocal => (MemoryPropertyDeviceLocalBit, true, GpuMemoryRole.DeviceLocal),
        VulkanBufferMemory.PreferDeviceLocal => (MemoryPropertyDeviceLocalBit, false, GpuMemoryRole.DeviceLocal),
        VulkanBufferMemory.HostCachedCoherent => (MemoryPropertyHostVisibleBit | MemoryPropertyHostCoherentBit | MemoryPropertyHostCachedBit, false, GpuMemoryRole.HostVisible),
        _ => throw new ArgumentOutOfRangeException(
            actualValue: memory,
            message: "The buffer memory is not a defined value.",
            paramName: nameof(memory)
        ),
    };
    /// <summary>Returns the <c>VkMemoryPropertyFlagBits</c> a memory type must carry to stand in when none carries
    /// <paramref name="memory"/>'s preferred properties (<see cref="MemoryProperties"/>): <c>HOST_VISIBLE</c> and
    /// <c>HOST_COHERENT</c> for <see cref="VulkanBufferMemory.HostCachedCoherent"/>, none otherwise.</summary>
    /// <param name="memory">The memory a buffer is allocated from.</param>
    /// <returns>The properties a fallback type carries.</returns>
    public static uint FallbackProperties(VulkanBufferMemory memory) =>
        ((memory == VulkanBufferMemory.HostCachedCoherent) ? (MemoryPropertyHostVisibleBit | MemoryPropertyHostCoherentBit) : 0u);
    /// <inheritdoc/>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeBytes"/> is zero, or <paramref name="memory"/> is not a defined value.</exception>
    /// <exception cref="VulkanException">A native creation, allocation, or bind call failed.</exception>
    /// <exception cref="InvalidOperationException">The buffer came back without a handle, or no compatible memory type was found.</exception>
    public VulkanBufferHandles Create(IVulkanDeviceContext device, uint usage, VulkanBufferMemory memory, ulong sizeBytes, string family) {
        ArgumentNullException.ThrowIfNull(argument: device);
        ArgumentOutOfRangeException.ThrowIfZero(value: sizeBytes);

        var (preferredProperties, requireProperties, role) = MemoryProperties(memory: memory);
        var commands = device.LogicalDevice.Commands;
        var instance = device.Instance.Commands;
        var createInfo = new VkBufferCreateInfo {
            SType = StructureTypeBufferCreateInfo,
            SharingMode = SharingModeExclusive,
            Size = sizeBytes,
            Usage = usage,
        };

        commands.CreateBuffer(
            commands.Handle,
            in createInfo,
            0,
            out var bufferHandle
        ).ThrowIfFailed(device: commands, operation: "vkCreateBuffer");

        if (0 == bufferHandle) {
            throw new InvalidOperationException(message: $"vkCreateBuffer returned success without a valid handle for a buffer of usage 0x{usage:X8}.");
        }

        var memoryHandle = ((nint)0);

        try {
            commands.GetBufferMemoryRequirements(
                commands.Handle,
                bufferHandle,
                out var memoryRequirements
            );
            instance.GetPhysicalDeviceMemoryProperties(
                device.LogicalDevice.PhysicalDevice.Handle,
                out var memoryProperties
            );

            memoryHandle = commands.Arena.Bind(
                family: family,
                image: false,
                memoryTypeIndex: VulkanMemoryTypes.FindIndex(
                    memoryProperties: in memoryProperties,
                    memoryTypeBits: memoryRequirements.MemoryTypeBits,
                    preferredProperties: preferredProperties,
                    requireProperties: requireProperties,
                    resourceDescription: $"a buffer of usage 0x{usage:X8}",
                    fallbackProperties: FallbackProperties(memory: memory)
                ),
                requirements: in memoryRequirements,
                resource: bufferHandle,
                role: role
            );
            return new VulkanBufferHandles(
                Buffer: bufferHandle,
                Device: commands,
                Memory: memoryHandle
            );
        } catch {
            commands.Destroy(
                destroy: commands.DestroyBuffer,
                handle: bufferHandle,
                memoryHandle: memoryHandle
            );
            throw;
        }
    }
    /// <inheritdoc/>
    public void Destroy(VulkanBufferHandles handles) =>
        handles.Device.Destroy(
            destroy: handles.Device.DestroyBuffer,
            handle: handles.Buffer,
            memoryHandle: handles.Memory
        );
    /// <inheritdoc/>
    /// <exception cref="VulkanException">The native memory mapping call failed.</exception>
    /// <exception cref="InvalidOperationException">The buffer is bound to an arena block that is not mapped, or no
    /// longer is, since the arena retired.</exception>
    public nint Map(VulkanBufferHandles handles, ulong sizeBytes) {
        // A buffer the arena bound is mapped for its block's life, at its offset; only the arena maps a block.
        if (handles.Device.Arena.TryMapped(pointer: out var blockMapping, resource: handles.Buffer)) {
            return blockMapping;
        }
        if (handles.Device.Arena.Owns(memory: handles.Memory)) {
            throw new InvalidOperationException(message: "A buffer bound to an arena block that holds no mapping cannot be mapped.");
        }

        handles.Device.MapMemory(
            handles.Device.Handle,
            handles.Memory,
            0,
            checked((nuint)sizeBytes),
            0,
            out var mappedMemory
        ).ThrowIfFailed(device: handles.Device, operation: "vkMapMemory");
        HostMappedViews.Add(address: mappedMemory, bytes: checked((long)sizeBytes), key: handles.Memory, name: DedicatedName);

        return mappedMemory;
    }
    /// <inheritdoc/>
    public void Unmap(VulkanBufferHandles handles) {
        // A block stays mapped while it lives, and only the arena unmaps it.
        if (handles.Device.Arena.Owns(memory: handles.Memory)) {
            return;
        }

        HostMappedViews.Remove(key: handles.Memory);
        handles.Device.UnmapMemory(
            handles.Device.Handle,
            handles.Memory
        );
    }
}
