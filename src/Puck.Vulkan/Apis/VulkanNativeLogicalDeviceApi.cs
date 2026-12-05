using System.Runtime.InteropServices;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan;

/// <summary>
/// The native implementation of <see cref="IVulkanLogicalDeviceApi"/>, marshaling to the device-creation,
/// queue-retrieval, and wait-idle entry points resolved from the Vulkan loader.
/// </summary>
[OpensGpuDevice]
public unsafe sealed class VulkanNativeLogicalDeviceApi : IVulkanLogicalDeviceApi {
    // A single over-sized, zeroed block per chained struct, with only its requested flags set (the first VkBool32
    // unless the request names others) and every other flag VK_FALSE; the driver reads exactly sizeof(struct) bytes
    // keyed off sType, so over-allocating is harmless but UNDER-allocating lets it read uninitialized memory
    // past the block, past which a too-small block
    // reads the adjacent block's sType as a bogus VkBool32. 256 bytes comfortably exceeds any
    // current Vulkan feature struct (even the aggregate VkPhysicalDeviceVulkan1xFeatures).
    private const int FeatureStructureByteSize = 256;
    // VkPhysicalDeviceFeatures is 55 consecutive VkBool32 fields.
    private const int PhysicalDeviceFeatureCount = 55;
    private const uint VkStructureTypeDeviceCreateInfo = 3;
    private const uint VkStructureTypeDeviceQueueCreateInfo = 2;
    // Values verified against the Vulkan SDK 1.4.350 header (vulkan_core.h).
    private const uint VkStructureTypePhysicalDeviceFeatures2 = 1000059000;

    private readonly IAllocator m_allocator;
    private readonly GpuDeviceMemoryWork? m_memory;
    private readonly VulkanProcResolver m_procedures;

    /// <summary>Initializes a new instance of the <see cref="VulkanNativeLogicalDeviceApi"/> class.</summary>
    /// <param name="allocator">The unmanaged allocator used to marshal native Vulkan structures.</param>
    /// <param name="procedures">The resolver the device's command table is resolved and counted through.</param>
    /// <param name="memory">The device-local memory counts each device's allocations join (<c>memory.vulkan</c>), or
    /// <see langword="null"/> to count none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="allocator"/> or <paramref name="procedures"/> is
    /// <see langword="null"/>.</exception>
    public VulkanNativeLogicalDeviceApi(IAllocator allocator, VulkanProcResolver procedures, GpuDeviceMemoryWork? memory = null) {
        ArgumentNullException.ThrowIfNull(argument: allocator);
        ArgumentNullException.ThrowIfNull(argument: procedures);

        m_allocator = allocator;
        m_memory = memory;
        m_procedures = procedures;
    }

    // Every chained VkPhysicalDevice*Features struct shares the layout
    // { uint sType; nint pNext; VkBool32 flags[N]; ... } — sType at 0, pNext one pointer
    // in, the first feature flag two pointers in, the whole thing pointer-aligned.
    private static readonly int FeatureStructurePNextOffset = IntPtr.Size;
    private static readonly int FeatureStructureFlagOffset = (IntPtr.Size * 2);

    /// <inheritdoc/>
    public VkResult CreateLogicalDevice(VulkanLogicalDeviceCreateRequest request, out VulkanDeviceCommands? device) {
        ArgumentNullException.ThrowIfNull(
            argument: request.Instance,
            paramName: nameof(request)
        );

        device = null;

        var createDevice = request.Instance.CreateDevice;

        var queues = request.Queues;
        var queuePriorities = new float[queues.Count];
        var queueInfos = new VkDeviceQueueCreateInfo[queues.Count];
        nint queuePrioritiesPointer = 0;
        nint queueInfosPointer = 0;
        Utf8StringArray? extensionNames = null;

        var featureIndices = request.EnabledFeatureIndices;
        // Each chained structure once, with the flags it enables: the first for a type the request names alone, and
        // each flag the request names past it.
        var featureStructureTypes = new List<(uint StructureType, List<int> Flags)>();
        void Chain(uint structureType, int flag) {
            var at = featureStructureTypes.FindIndex(match: entry => (entry.StructureType == structureType));

            if (at < 0) { featureStructureTypes.Add(item: (structureType, [flag])); } else if (!featureStructureTypes[at].Flags.Contains(item: flag)) { featureStructureTypes[at].Flags.Add(item: flag); }
        }
        foreach (var structureType in request.EnabledFeatureStructureTypes) { Chain(structureType: structureType, flag: 0); }
        foreach (var flag in (request.EnabledFeatureFlags ?? [])) { Chain(structureType: flag.StructureType, flag: flag.Flag); }
        var hasFeatureChain = (featureStructureTypes.Count > 0);

        // Only allocated for the no-chain path; the chain path writes base features straight
        // into the VkPhysicalDeviceFeatures2.Features block instead.
        var enabledFeaturesBuffer = nint.Zero;
        var featureBlocks = new nint[(hasFeatureChain
            ? featureStructureTypes.Count
            : 0)];

        try {
            // One priority per queue, each queue's create info pointing at its own element.
            for (var index = 0; (index < queues.Count); index++) {
                queuePriorities[index] = queues[index].Priority;
            }

            queuePrioritiesPointer = VulkanMarshalHelpers.AllocateArray(
                allocator: m_allocator,
                values: queuePriorities
            );

            for (var index = 0; (index < queues.Count); index++) {
                queueInfos[index] = new VkDeviceQueueCreateInfo {
                    PQueuePriorities = (queuePrioritiesPointer + (index * sizeof(float))),
                    QueueCount = 1,
                    QueueFamilyIndex = queues[index].FamilyIndex,
                    SType = VkStructureTypeDeviceQueueCreateInfo,
                };
            }

            queueInfosPointer = VulkanMarshalHelpers.AllocateArray(
                allocator: m_allocator,
                values: queueInfos
            );
            extensionNames = Utf8StringArray.Create(
                allocator: m_allocator,
                values: request.ExtensionNames
            );

            var createInfo = new VkDeviceCreateInfo {
                EnabledExtensionCount = ((uint)extensionNames.Count),
                PQueueCreateInfos = queueInfosPointer,
                PpEnabledExtensionNames = extensionNames.Pointer,
                QueueCreateInfoCount = ((uint)queueInfos.Length),
                SType = VkStructureTypeDeviceCreateInfo,
            };

            // VkPhysicalDeviceFeatures2 is a stack local; vkCreateDevice consumes the whole
            // chain synchronously below, so its address (and the unmanaged blocks linked off
            // it) stay valid for the call.
            var features2 = new VkPhysicalDeviceFeatures2 {
                SType = VkStructureTypePhysicalDeviceFeatures2,
            };

            if (hasFeatureChain) {
                // Build the pNext chain generically: one { sType, pNext, VkBool32 flags } block per requested
                // feature struct, its requested flags set. Order is immaterial to vkCreateDevice.
                nint chainHead = 0;

                for (var index = 0; (index < featureStructureTypes.Count); index++) {
                    var block = m_allocator.Alloc(size: FeatureStructureByteSize);

                    featureBlocks[index] = block;
                    new Span<byte>(
                        length: FeatureStructureByteSize,
                        pointer: ((void*)block)
                    ).Clear();
                    Marshal.WriteInt32(
                        ofs: 0,
                        ptr: block,
                        val: unchecked((int)featureStructureTypes[index].StructureType)
                    );
                    Marshal.WriteIntPtr(
                        ofs: FeatureStructurePNextOffset,
                        ptr: block,
                        val: chainHead
                    );
                    foreach (var flag in featureStructureTypes[index].Flags) {
                        Marshal.WriteInt32(
                            ofs: (FeatureStructureFlagOffset + (flag * sizeof(uint))),
                            ptr: block,
                            val: 1
                        );
                    }
                    chainHead = block;
                }

                // The spec requires pEnabledFeatures to be null when a Features2 chain is
                // used; the base feature flags live in Features2.Features instead.
                for (var index = 0; (index < featureIndices.Count); index++) {
                    features2.Features[((int)featureIndices[index])] = 1u;
                }

                features2.PNext = chainHead;
                createInfo.PNext = ((nint)(&features2));
            } else if (featureIndices.Count > 0) {
                enabledFeaturesBuffer = m_allocator.Alloc(size: (PhysicalDeviceFeatureCount * sizeof(uint)));
                new Span<byte>(
                    length: (PhysicalDeviceFeatureCount * sizeof(uint)),
                    pointer: ((void*)enabledFeaturesBuffer)
                ).Clear();
                for (var index = 0; (index < featureIndices.Count); index++) {
                    Marshal.WriteInt32(
                        ofs: (((int)featureIndices[index]) * sizeof(uint)),
                        ptr: enabledFeaturesBuffer,
                        val: 1
                    );
                }

                createInfo.PEnabledFeatures = enabledFeaturesBuffer;
            }

            var result = createDevice(
                request.PhysicalDevice.Handle,
                in createInfo,
                0,
                out var deviceHandle
            );

            if (
                (VkResult.Success == result) &&
                (0 != deviceHandle)
            ) {
                try {
                    device = new VulkanDeviceCommands(
                        addressBindings: (request.ExtensionNames.Contains(value: VulkanDeviceAddressBindings.ExtensionName) ? request.AddressBindings : null),
                        bufferMarkersEnabled: request.ExtensionNames.Contains(value: VulkanBufferMarkers.ExtensionName),
                        deviceHandle: deviceHandle,
                        checkpointsEnabled: request.ExtensionNames.Contains(value: VulkanDeviceCheckpoints.ExtensionName),
                        deviceFaultEnabled: (request.ExtensionNames.Contains(value: VulkanDeviceFault.ExtensionName) && request.EnabledFeatureStructureTypes.Contains(value: VulkanDeviceFault.FeatureStructureType)),
                        drawIndirectCountEnabled: request.ExtensionNames.Contains(value: VulkanDeviceCommands.DrawIndirectCountExtension),
                        multiDrawIndirectEnabled: request.EnabledFeatureIndices.Contains(value: 9u),
                        memory: m_memory,
                        procedures: m_procedures,
                        rayQueryEnabled: request.ExtensionNames.Contains(value: Factories.VulkanLogicalDeviceFactory.RayQueryExtension),
                        memoryPriorityEnabled: request.ExtensionNames.Contains(value: Factories.VulkanLogicalDeviceFactory.MemoryPriorityExtension)
                    );
                    // The heaps are registered before the device's first counted allocation; its teardown ends them
                    // (VulkanLogicalDevice.Dispose).
                    if (request.MemorySegments is { } segments) {
                        m_memory?.BeginDevice(device: deviceHandle, segments: segments);
                    }
                } catch {
                    DestroyUnresolvedDevice(deviceHandle: deviceHandle);

                    throw;
                }
            }

            return result;
        } finally {
            m_allocator.Free(ptr: queueInfosPointer);
            m_allocator.Free(ptr: queuePrioritiesPointer);
            extensionNames?.Dispose();
            foreach (var block in featureBlocks) {
                if (0 != block) {
                    m_allocator.Free(ptr: block);
                }
            }

            if (0 != enabledFeaturesBuffer) {
                m_allocator.Free(ptr: enabledFeaturesBuffer);
            }
        }
    }
    /// <inheritdoc/>
    public void DestroyDevice(VulkanDeviceCommands device) {
        if (device is null) {
            return;
        }

        device.DestroyDevice(
            device.Handle,
            0
        );
    }
    /// <inheritdoc/>
    public nint GetDeviceQueue(VulkanDeviceCommands device, uint queueFamilyIndex, uint queueIndex) {
        ArgumentNullException.ThrowIfNull(argument: device);

        device.GetDeviceQueue(
            device.Handle,
            queueFamilyIndex,
            queueIndex,
            out var queueHandle
        );
        return queueHandle;
    }
    /// <inheritdoc/>
    public VkResult WaitIdle(VulkanDeviceCommands device) {
        ArgumentNullException.ThrowIfNull(argument: device);

        return device.DeviceWaitIdle(device.Handle);
    }

    // A device whose command table could not be built is still a live VkDevice; destroy it before the failure
    // propagates, resolving vkDestroyDevice alone because no table exists to hold it.
    private unsafe void DestroyUnresolvedDevice(nint deviceHandle) {
        var destroyDevice = ((delegate* unmanaged[Cdecl]<nint, nint, void>)m_procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyDevice"u8
        ));

        if (null != destroyDevice) {
            destroyDevice(
                deviceHandle,
                0
            );
        }
    }
}
