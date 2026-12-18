using Puck.Abstractions;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan.Factories;

/// <summary>
/// The default <see cref="IVulkanLogicalDeviceFactory"/>: it creates a logical device, enabling the
/// swapchain extension and every feature a shipped shader module's SPIR-V capabilities need
/// (<see cref="VulkanShaderCapabilities.Enabled"/>: <c>geometryShader</c>, <c>shaderInt64</c>,
/// <c>shaderBufferInt64Atomics</c>, <c>shaderClipDistance</c>, <c>shaderStorageImageExtendedFormats</c>,
/// <c>shaderStorageImageWriteWithoutFormat</c>, <c>shaderDrawParameters</c> and
/// <c>shaderDemoteToHelperInvocation</c>), with <c>shaderSampledImageArrayDynamicIndexing</c>,
/// <c>fragmentStoresAndAtomics</c> and <c>timelineSemaphore</c>, always, refusing a device without any of them or
/// without the subgroup votes, arithmetic and ballots its kernels and fragments run
/// (<see cref="RequireSubgroupSupport"/>); and the optional pipeline-executable-properties,
/// storage-image-read-without-format, external memory and semaphore,
/// and GPU capability-floor (fp16, 16-bit storage, subgroup-size-control) features only when the
/// physical device supports them.
/// </summary>
public sealed class VulkanLogicalDeviceFactory : IVulkanLogicalDeviceFactory {
    /// <summary>Diagnostic introspection extension (compiled register counts etc.); enabled
    /// whenever supported. Pure read-back — it changes no pipeline codegen by itself, so
    /// enabling it is pixel-neutral.</summary>
    private const string PipelineExecutablePropertiesExtension = "VK_KHR_pipeline_executable_properties";
    private const uint StructureTypePhysicalDevice16BitStorageFeatures = 1000083000;
    // Vulkan 1.3 core; the first VkBool32 is shaderDemoteToHelperInvocation. The seat-local screen-door fade
    // discards fragments in the mesh and glass passes. Verified against Vulkan SDK 1.4.350 vulkan_core.h.
    private const uint StructureTypePhysicalDeviceShaderDemoteToHelperInvocationFeatures = 1000276000;
    // Extension feature struct sTypes, verified against the Vulkan SDK 1.4.350 header
    // (vulkan_core.h). Each enables the struct's first VkBool32 when chained.
    private const uint StructureTypePhysicalDevicePipelineExecutablePropertiesFeaturesKhr = 1000269000;
    // CAUTION: the present_id block has TWO adjacent sTypes that are easy to transpose —
    // VK_STRUCTURE_TYPE_PRESENT_ID_KHR = 1000294000 (the present-info struct, used at present time in
    // VulkanNativeFramePresentationApi) and VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PRESENT_ID_FEATURES_KHR = 1000294001
    // (the FEATURE struct, used here). Swapping them silently breaks the feature query AND device creation. (1000294001)
    private const uint StructureTypePhysicalDevicePresentIdFeaturesKhr = 1000294001;
    private const uint StructureTypePhysicalDevicePresentWaitFeaturesKhr = 1000248000;
    // The GPU capability floor requires fp16 arithmetic and 16-bit storage — supported at 2× rate on all four target
    // GPUs (Turing / RDNA2 / RDNA3) — plus subgroup-size-control from Vulkan 1.3. Each is enabled only when the
    // device reports it, through the generic single-flag chain: the FIRST VkBool32 of each struct is exactly the
    // feature wanted — shaderFloat16 / storageBuffer16BitAccess / subgroupSizeControl — so the chain reaches it.
    // Enabling these features is pixel- and performance-neutral until a kernel uses them. Do not route them through the aggregate
    // VkPhysicalDeviceVulkan1xFeatures structs — their flags are not first, so the single-flag chain would miss them.
    private const uint StructureTypePhysicalDeviceShaderFloat16Int8Features = 1000082000;
    // 1000225002 = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_SUBGROUP_SIZE_CONTROL_FEATURES (verified against the Vulkan SDK
    // 1.4.350 header). NOT 1000225001 — that is VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_REQUIRED_SUBGROUP_SIZE_CREATE_INFO,
    // the pipeline-stage create-info; probing the device's Features2 with it returns FALSE on hardware that DOES
    // support the feature.
    private const uint StructureTypePhysicalDeviceSubgroupSizeControlFeatures = 1000225002;
    // VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_TIMELINE_SEMAPHORE_FEATURES; its first VkBool32 is timelineSemaphore, which a
    // device-wide retirement timeline and an imported Direct3D 12 shared fence need.
    private const uint StructureTypePhysicalDeviceTimelineSemaphoreFeatures = 1000207000;
    private const string SwapchainExtension = "VK_KHR_swapchain";

    /// <summary>Win32 external-memory import, for sampling a texture another backend (Direct3D 12) produced
    /// without a CPU round-trip. Enabled whenever supported; the base extension is core in Vulkan 1.1, only
    /// the win32 handle-import entry points need the extension. Pixel-neutral when unused.</summary>
    private static readonly string[] ExternalMemoryExtensions = [
        "VK_KHR_external_memory",
        "VK_KHR_external_memory_win32",
    ];
    /// <summary>Win32 external-semaphore import, for waiting on a Direct3D 12 shared fence imported as a timeline
    /// semaphore (<c>VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_D3D12_FENCE_BIT</c>). Enabled whenever supported, with the
    /// timeline-semaphore feature; the base extension is core in Vulkan 1.1.</summary>
    private static readonly string[] ExternalSemaphoreExtensions = [
        "VK_KHR_external_semaphore",
        "VK_KHR_external_semaphore_win32",
    ];
    /// <summary>Closed-loop present-timing extensions: <c>present_id</c> tags each present, <c>present_wait</c> blocks
    /// until it is displayed. Enabled only when both extensions AND both features are supported; otherwise the host pacer
    /// stays open-loop. present_wait depends on present_id, so both are required together.</summary>
    private static readonly string[] PresentTimingExtensions = [
        "VK_KHR_present_id",
        "VK_KHR_present_wait",
    ];
    /// <summary>The display's refresh cycle as the presentation engine shows the swapchain's frames
    /// (<c>vkGetRefreshCycleDurationGOOGLE</c>, <see cref="Interop.VulkanSwapchain.RefreshCycleNanoseconds"/>): Gamescope's
    /// WSI layer offers it on every device, a Steam Deck's included, and answers the panel's cycle or Steam's frame limit
    /// once its compositor has sent the window's, where no window protocol tells a game either. Enabled whenever a
    /// presenting device offers it; it adds nothing to a present unless one chains its timing structure, which none
    /// does.</summary>
    private const string DisplayTimingExtension = "VK_GOOGLE_display_timing";

    // The 0-based VkPhysicalDeviceFeatures flag index of shaderSampledImageArrayDynamicIndexing: an array of sampled
    // images or samplers may be indexed by a dynamically uniform value, as the SDF screen shading always indexes its
    // screen sources and samplers, so a device without it is refused.
    private const uint SampledImageArrayDynamicIndexingFeatureIndex = 34u;
    // The 0-based VkPhysicalDeviceFeatures flag index of fragmentStoresAndAtomics: a fragment stage may write and
    // atomically add to storage buffers, as the SDF mesh pass's fragments count the texels they write, so a device without
    // it is refused.
    private const uint FragmentStoresAndAtomicsFeatureIndex = 26u;
    // The 0-based VkPhysicalDeviceFeatures flag index of shaderStorageImageExtendedFormats, which an r8 or rg8 storage
    // image needs (the SPIR-V StorageImageExtendedFormats capability): an author's shader interface may declare one
    // (ShaderInterface.StorageFormatSpelling).
    private const uint StorageImageExtendedFormatsFeatureIndex = 29u;
    // The 0-based VkPhysicalDeviceFeatures flag index of shaderStorageImageWriteWithoutFormat, which a storage image
    // written with no format qualifier needs (the SPIR-V StorageImageWriteWithoutFormat capability): a probe kernel
    // writes its output that way, so one kernel serves every output format.
    private const uint StorageImageWriteWithoutFormatFeatureIndex = 32u;
    // The 0-based VkPhysicalDeviceFeatures flag index of shaderClipDistance: the SDF mesh and shadow passes' vertex stages
    // write a clip distance, which clips a body straddling a portal at the portal's glass.
    private const uint ClipDistanceFeatureIndex = 37u;
    // The 0-based VkPhysicalDeviceFeatures flag index of geometryShader, which a fragment stage's PrimitiveId needs (the
    // SPIR-V Geometry capability): the SDF mesh and glass passes' indexed draws name the triangle a fragment covers by it.
    private const uint GeometryShaderFeatureIndex = 4u;
    // The 0-based VkPhysicalDeviceFeatures flag index of shaderInt64, which a 64-bit integer in a shader needs (the SPIR-V
    // Int64 capability): the glass raster's layer list keys its faces in 64-bit words.
    private const uint ShaderInt64FeatureIndex = 40u;
    // VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_SHADER_ATOMIC_INT64_FEATURES (Vulkan 1.2 core), whose first VkBool32 is
    // shaderBufferInt64Atomics (the SPIR-V Int64Atomics capability on storage buffers): the glass raster's layer list
    // keeps the nearest faces by 64-bit atomic maximum.
    private const uint StructureTypePhysicalDeviceShaderAtomicInt64Features = 1000180000;
    // Optional storage-buffer indexing, retained as a support reading only.
    private const uint StorageBufferArrayDynamicIndexingFeatureIndex = 35u;
    // The sparse flags among VkPhysicalDeviceFeatures (sparseBinding, sparseResidencyBuffer, sparseResidencyAliased),
    // Binding and buffer residency are enabled together when a binding queue is available; aliasing remains a reading.
    private const int SparseBindingFeatureIndex = 44;
    private const int SparseResidencyAliasedFeatureIndex = 52;
    private const int SparseResidencyBufferFeatureIndex = 45;
    // VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DESCRIPTOR_INDEXING_FEATURES (Vulkan 1.2 core), whose sixth VkBool32 (index 5) is
    // shaderStorageBufferArrayNonUniformIndexing, retained as a support reading only.
    private const uint StructureTypePhysicalDeviceDescriptorIndexingFeatures = 1000161001;
    private const int StorageBufferArrayNonUniformIndexingFlag = 5;
    // VK_EXT_memory_priority and VK_EXT_pageable_device_local_memory, each with its feature structure whose first VkBool32
    // is the feature (memoryPriority, pageableDeviceLocalMemory), read for the capability record; a device is created with
    // the first, which VulkanMemoryArena's blocks chain a priority through, and never with the second.
    /// <summary>The extension whose presence among a device's enabled extensions says its memory blocks may carry a
    /// priority (<see cref="GpuResidencyPriority"/>).</summary>
    public const string MemoryPriorityExtension = "VK_EXT_memory_priority";
    private const string PageableDeviceLocalMemoryExtension = "VK_EXT_pageable_device_local_memory";
    private const uint StructureTypePhysicalDeviceMemoryPriorityFeatures = 1000238000;
    private const uint StructureTypePhysicalDevicePageableDeviceLocalMemoryFeatures = 1000412000;
    // Ray queries (GpuOptionalCapabilities.RayQuery): the three extensions, and the three feature structures whose first
    // VkBool32 is the feature (accelerationStructure, rayQuery, bufferDeviceAddress), verified against the Vulkan SDK
    // 1.4.363 header (vulkan_core.h). VK_KHR_acceleration_structure requires VK_KHR_deferred_host_operations and the
    // Vulkan 1.2 bufferDeviceAddress feature, through which a build reads its inputs and a structure is addressed.
    private static readonly string[] RayQueryExtensions = [
        "VK_KHR_deferred_host_operations",
        "VK_KHR_acceleration_structure",
        RayQueryExtension,
    ];
    /// <summary>The extension whose presence among a device's enabled extensions says it was created with ray queries,
    /// and so with acceleration structures and buffer device addresses.</summary>
    public const string RayQueryExtension = "VK_KHR_ray_query";
    private static readonly uint[] RayQueryFeatureStructureTypes = [
        StructureTypePhysicalDeviceBufferDeviceAddressFeatures,
        StructureTypePhysicalDeviceAccelerationStructureFeaturesKhr,
        StructureTypePhysicalDeviceRayQueryFeaturesKhr,
    ];
    private const uint StructureTypePhysicalDeviceBufferDeviceAddressFeatures = 1000257000;
    private const uint StructureTypePhysicalDeviceAccelerationStructureFeaturesKhr = 1000150013;
    private const uint StructureTypePhysicalDeviceRayQueryFeaturesKhr = 1000348013;

    // The base features every device is created with, in index order, the order they are enabled in, each with its name and what needs
    // it; a device reporting any of them absent is refused naming it.
    private static readonly (uint Index, string Feature, string Need)[] RequiredBaseFeatures = [
        (GeometryShaderFeatureIndex, "geometryShader", "the SDF mesh and glass passes' fragments read the triangle they cover as their primitive id"),
        (FragmentStoresAndAtomicsFeatureIndex, "fragmentStoresAndAtomics", "the SDF mesh pass's fragments need to count the texels they write"),
        (StorageImageExtendedFormatsFeatureIndex, "shaderStorageImageExtendedFormats", "an author's shader interface may declare an r8 or rg8 storage image"),
        (StorageImageWriteWithoutFormatFeatureIndex, "shaderStorageImageWriteWithoutFormat", "a probe kernel writes its output storage image without a format qualifier"),
        (SampledImageArrayDynamicIndexingFeatureIndex, "shaderSampledImageArrayDynamicIndexing", "the SDF screen shading needs to index its screen sources and samplers"),
        (ClipDistanceFeatureIndex, "shaderClipDistance", "the SDF mesh and shadow passes clip a body straddling a portal at its glass"),
        (ShaderInt64FeatureIndex, "shaderInt64", "the SDF glass raster keys its layer list in 64-bit words"),
    ];

    // The subgroup support every device is created with, each with its name and what needs it, a device reporting any
    // absent is refused naming it. Vulkan 1.1 guarantees only basic operations in compute; the SPIR-V GroupNonUniform*
    // capabilities a module declares are valid only where VkPhysicalDeviceSubgroupProperties reports their operation class
    // and the module's stage (the Vulkan specification's SPIR-V capabilities appendix). VkShaderStageFlagBits and
    // VkSubgroupFeatureFlagBits values from vulkan_core.h.
    private static readonly (uint Stages, uint Operations, string Name, string Need)[] RequiredSubgroupSupport = [
        (0x30u, 0x1u, "basic subgroup operations in compute and fragment stages", "the kernels and the shadow glass fragment run basic subgroup operations"),
        (0x20u, 0x2u, "subgroup votes in compute stages", "the glass and views-filter kernels vote across a subgroup"),
        (0x30u, 0x4u, "subgroup arithmetic in compute and fragment stages", "the kernels and the mesh, glass, film-grain and overlay fragments sum across a subgroup"),
        (0x30u, 0x8u, "subgroup ballots in compute and fragment stages", "the kernels and the mesh, glass, film-grain and overlay fragments ballot across a subgroup"),
    ];

    // 0-based VkPhysicalDeviceFeatures flag indices enabled only when the device reports them: storage-image reads
    // without a shader format qualifier (shaderStorageImageReadWithoutFormat), and dynamic indexing of storage-image
    // arrays; no shader declares the capabilities they enable (VulkanShaderCapabilities.Enabled lists none of them).
    // Multi-draw permits native counted drawing and the batched fixed-count fallback. First-instance support is
    // optional too; GPU mesh identities use DrawIndex instead and keep firstInstance zero.
    private const uint MultiDrawIndirectFeatureIndex = 9u;
    private const uint DrawIndirectFirstInstanceFeatureIndex = 10u;

    private static readonly uint[] OptionalBaseFeatureIndices = [MultiDrawIndirectFeatureIndex, DrawIndirectFirstInstanceFeatureIndex, 31u, 36u];

    // Whether the device permits several indirect records in one call.
    private static bool SupportsIndirectDrawFeatures(IReadOnlyList<bool> support) =>
        ((MultiDrawIndirectFeatureIndex < support.Count) && support[((int)MultiDrawIndirectFeatureIndex)]);

    private readonly IVulkanLogicalDeviceApi m_logicalDeviceApi;
    private readonly IVulkanPhysicalDeviceApi m_physicalDeviceApi;
    private readonly GpuPipelineCacheStore? m_pipelineCacheStore;
    private readonly GpuPipelineCacheWork m_pipelineCacheWork;
    private readonly IVulkanFrameSynchronizationApi? m_synchronization;

    // Enable the GPU capability-floor features (fp16, 16-bit storage, subgroup-size-control) on any device that reports
    // them. Core-promoted (Vulkan 1.1/1.2/1.3), so no device extension is needed — just the chained feature struct.
    private void AppendCapabilityFloorFeatures(
        List<uint> featureStructureTypes,
        VulkanInstanceCommands instance,
        nint physicalDeviceHandle
    ) {
        var shaderFloat16 = m_physicalDeviceApi.IsExtensionFeatureSupported(
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle,
            structureType: StructureTypePhysicalDeviceShaderFloat16Int8Features
        );

        if (shaderFloat16) {
            featureStructureTypes.Add(item: StructureTypePhysicalDeviceShaderFloat16Int8Features);
        }

        var storage16Bit = m_physicalDeviceApi.IsExtensionFeatureSupported(
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle,
            structureType: StructureTypePhysicalDevice16BitStorageFeatures
        );

        if (storage16Bit) {
            featureStructureTypes.Add(item: StructureTypePhysicalDevice16BitStorageFeatures);
        }

        var subgroupSizeControl = m_physicalDeviceApi.IsExtensionFeatureSupported(
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle,
            structureType: StructureTypePhysicalDeviceSubgroupSizeControlFeatures
        );

        if (subgroupSizeControl) {
            featureStructureTypes.Add(item: StructureTypePhysicalDeviceSubgroupSizeControlFeatures);
        }

        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[capability-floor] shaderFloat16 {(shaderFloat16
            ? "ENABLED"
            : "unavailable")}, storageBuffer16BitAccess {(storage16Bit
            ? "ENABLED"
            : "unavailable")}, subgroupSizeControl {(subgroupSizeControl
            ? "ENABLED"
            : "unavailable")}");
    }
    private static IReadOnlyList<VulkanDeviceQueueCreateRequest> BuildQueues(
        VulkanQueueFamilySelection queueFamilySelection, uint? sparseFamily
    ) {
        var families = new List<uint> { queueFamilySelection.GraphicsFamilyIndex };

        if (!families.Contains(item: queueFamilySelection.PresentFamilyIndex)) { families.Add(item: queueFamilySelection.PresentFamilyIndex); }
        if ((sparseFamily is { } sparse) && !families.Contains(item: sparse)) { families.Add(item: sparse); }
        return families.Select(selector: static family => new VulkanDeviceQueueCreateRequest(FamilyIndex: family, Priority: 1.0f)).ToArray();
    }

    /// <summary>Selects a sparse binding queue only when both buffer features are supported. Prefers the graphics
    /// family, otherwise the first nonempty sparse family. Aliasing and strict non-residency are not requirements.</summary>
    /// <param name="support">The base feature flags.</param>
    /// <param name="families">The actual queue families.</param>
    /// <param name="graphicsFamily">The graphics family index.</param>
    /// <returns>The binding family, or null for contiguous backing.</returns>
    public static uint? SparseFamilyOf(IReadOnlyList<bool> support, IReadOnlyList<VkQueueFamilyInfo> families, uint graphicsFamily) {
        if ((support.Count <= SparseResidencyBufferFeatureIndex) || !support[SparseBindingFeatureIndex] || !support[SparseResidencyBufferFeatureIndex]) { return null; }
        uint? first = null;

        foreach (var family in families) {
            if ((family.QueueCount == 0) || ((family.Flags & VkQueueFlags.SparseBinding) == 0)) { continue; }
            if (family.Index == graphicsFamily) { return family.Index; }
            first ??= family.Index;
        }
        return first;
    }

    /// <summary>Returns the backing a physical device offers (<see cref="GpuBackingSupport"/>), beyond what its sparse
    /// properties already put in its capabilities: the sparse base features, a queue family that binds sparse memory,
    /// storage-buffer array indexing, and the memory priority and pageable device-local memory extensions, each present
    /// with its feature reported. These readings enable nothing themselves: the device is created with the memory priority
    /// extension where it reports it (<see cref="MemoryPriorityExtension"/>).</summary>
    private GpuBackingSupport BackingOf(VulkanInstanceCommands instance, nint physicalDeviceHandle, IReadOnlyList<bool> support, IReadOnlyList<VkQueueFamilyInfo> families) {
        bool Base(int index) => ((index < support.Count) && support[index]);
        bool Extension(string name, uint structureType) => SupportsExtensionFeature(extension: name, instance: instance, physicalDeviceHandle: physicalDeviceHandle, structureType: structureType);

        var backing = GpuBackingSupport.None;

        if (Base(index: SparseBindingFeatureIndex)) { backing |= GpuBackingSupport.SparseBinding; }
        if (Base(index: SparseResidencyBufferFeatureIndex)) { backing |= GpuBackingSupport.SparseResidencyBuffer; }
        if (Base(index: SparseResidencyAliasedFeatureIndex)) { backing |= GpuBackingSupport.SparseResidencyAliased; }
        if (Base(index: ((int)StorageBufferArrayDynamicIndexingFeatureIndex))) { backing |= GpuBackingSupport.BufferArrayDynamicIndexing; }
        if (families.Any(predicate: static family => ((family.QueueCount > 0) && ((family.Flags & VkQueueFlags.SparseBinding) != 0)))) {
            backing |= GpuBackingSupport.SparseQueue;
        }
        if (m_physicalDeviceApi.IsExtensionFeatureSupported(flag: StorageBufferArrayNonUniformIndexingFlag, instance: instance,
            physicalDeviceHandle: physicalDeviceHandle, structureType: StructureTypePhysicalDeviceDescriptorIndexingFeatures)) {
            backing |= GpuBackingSupport.BufferArrayNonUniformIndexing;
        }
        if (Extension(name: MemoryPriorityExtension, structureType: StructureTypePhysicalDeviceMemoryPriorityFeatures)) { backing |= GpuBackingSupport.MemoryPriority; }
        if (Extension(name: PageableDeviceLocalMemoryExtension, structureType: StructureTypePhysicalDevicePageableDeviceLocalMemoryFeatures)) { backing |= GpuBackingSupport.PageableDeviceLocal; }

        return backing;
    }
    // Whether a physical device has an extension with its feature structure's first feature reported.
    private bool SupportsExtensionFeature(string extension, VulkanInstanceCommands instance, nint physicalDeviceHandle, uint structureType) => (
        m_physicalDeviceApi.HasDeviceExtension(extensionName: extension, instance: instance, physicalDeviceHandle: physicalDeviceHandle) &&
        m_physicalDeviceApi.IsExtensionFeatureSupported(instance: instance, physicalDeviceHandle: physicalDeviceHandle, structureType: structureType)
    );
    /// <summary>Gets the optional capabilities every device this factory creates is created without even where it reports
    /// them (<see cref="GpuDeviceCapabilities.Withheld"/>). The presenter registration sets it from
    /// <c>GpuDeviceOptions.Withheld</c>.</summary>
    public GpuOptionalCapabilities Withheld { get; init; }
    /// <summary>Requests a separate binding queue family where available. A headless
    /// qualification run uses this to exercise the cross-queue timeline.</summary>
    public bool PreferSeparateSparseQueue { get; init; }
    /// <summary>Gets whether every device this factory creates enables <see cref="VulkanBufferMarkers.ExtensionName"/>
    /// where it is present, so its queue keeps live breadcrumbs (<see cref="VulkanLogicalDevice.QueueBreadcrumbs"/>). The
    /// presenter registration sets it from <c>GpuDeviceOptions.Breadcrumbs</c>.</summary>
    public bool Breadcrumbs { get; init; }

    // The optional capabilities a physical device reports: ray queries where the three extensions and their three
    // features are all present.
    private GpuOptionalCapabilities OptionalOf(VulkanInstanceCommands instance, nint physicalDeviceHandle) {
        foreach (var extension in RayQueryExtensions) {
            if (!m_physicalDeviceApi.HasDeviceExtension(extensionName: extension, instance: instance, physicalDeviceHandle: physicalDeviceHandle)) { return GpuOptionalCapabilities.None; }
        }
        foreach (var structureType in RayQueryFeatureStructureTypes) {
            if (!m_physicalDeviceApi.IsExtensionFeatureSupported(instance: instance, physicalDeviceHandle: physicalDeviceHandle, structureType: structureType)) { return GpuOptionalCapabilities.None; }
        }

        return GpuOptionalCapabilities.RayQuery;
    }
    private (IReadOnlyList<string> ExtensionNames, IReadOnlyList<uint> FeatureStructureTypes) ComposeExtensionsAndFeatures(
        VulkanInstanceCommands instance,
        nint physicalDeviceHandle,
        IReadOnlyList<bool> support,
        bool reportsAddresses,
        GpuOptionalCapabilities optional,
        bool presents
    ) {
        // VK_KHR_swapchain requires VK_KHR_surface on the instance, and the present-timing pair requires the swapchain,
        // so a headless instance's device enables none of them.
        var extensions = (presents ? new List<string> { SwapchainExtension } : []);
        var featureStructureTypes = new List<uint>();

        if (!m_physicalDeviceApi.IsExtensionFeatureSupported(
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle,
            structureType: StructureTypePhysicalDeviceShaderDemoteToHelperInvocationFeatures
        )) {
            throw VulkanResultExtensions.Unavailable(reason: "The Vulkan device does not report shaderDemoteToHelperInvocation, which the view-local character fade needs to discard fragments.");
        }
        featureStructureTypes.Add(item: StructureTypePhysicalDeviceShaderDemoteToHelperInvocationFeatures);
        // Core in Vulkan 1.1; DrawIndex lets every indirect record carry its own identity without requiring the optional
        // drawIndirectFirstInstance base feature. Query support before enabling it for the vertex pipelines.
        const uint ShaderDrawParameters = 1000063000u;

        if (!m_physicalDeviceApi.IsExtensionFeatureSupported(instance: instance, physicalDeviceHandle: physicalDeviceHandle, structureType: ShaderDrawParameters)) {
            throw VulkanResultExtensions.Unavailable(reason: "The Vulkan device does not report shaderDrawParameters, which GPU mesh selection needs to read indirect draw identities.");
        }
        featureStructureTypes.Add(item: ShaderDrawParameters);
        if (!m_physicalDeviceApi.IsExtensionFeatureSupported(instance: instance, physicalDeviceHandle: physicalDeviceHandle, structureType: StructureTypePhysicalDeviceShaderAtomicInt64Features)) {
            throw VulkanResultExtensions.Unavailable(reason: "The Vulkan device does not report shaderBufferInt64Atomics, which the SDF glass raster's layer list needs to keep the nearest faces.");
        }
        featureStructureTypes.Add(item: StructureTypePhysicalDeviceShaderAtomicInt64Features);
        var drawIndirectCount = (SupportsIndirectDrawFeatures(support: support) && m_physicalDeviceApi.HasDeviceExtension(
            extensionName: VulkanDeviceCommands.DrawIndirectCountExtension, instance: instance, physicalDeviceHandle: physicalDeviceHandle));

        if (drawIndirectCount) {
            extensions.Add(item: VulkanDeviceCommands.DrawIndirectCountExtension);
        }
        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[draw-indirect-count] {VulkanDeviceCommands.DrawIndirectCountExtension} {(drawIndirectCount ? "ENABLED" : "unavailable")}");

        var deviceFault = SupportsExtensionFeature(extension: VulkanDeviceFault.ExtensionName, instance: instance, physicalDeviceHandle: physicalDeviceHandle, structureType: VulkanDeviceFault.FeatureStructureType);

        if (deviceFault) {
            extensions.Add(item: VulkanDeviceFault.ExtensionName);
            featureStructureTypes.Add(item: VulkanDeviceFault.FeatureStructureType);
        }
        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[device-fault] VK_EXT_device_fault {(deviceFault ? "ENABLED" : "unavailable")}");

        // A budget and usage per heap; without it the memory reading's budgets are the heap sizes, marked estimates.
        var memoryBudget = m_physicalDeviceApi.HasDeviceExtension(
            extensionName: VulkanLogicalDevice.MemoryBudgetExtension, instance: instance, physicalDeviceHandle: physicalDeviceHandle);

        if (memoryBudget) {
            extensions.Add(item: VulkanLogicalDevice.MemoryBudgetExtension);
        }
        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[memory-budget] {VulkanLogicalDevice.MemoryBudgetExtension} {(memoryBudget ? "ENABLED" : "unavailable (estimated from heap sizes)")}");

        var checkpoints = m_physicalDeviceApi.HasDeviceExtension(
            extensionName: VulkanDeviceCheckpoints.ExtensionName, instance: instance, physicalDeviceHandle: physicalDeviceHandle);

        if (checkpoints) {
            extensions.Add(item: VulkanDeviceCheckpoints.ExtensionName);
        }
        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[device-fault] {VulkanDeviceCheckpoints.ExtensionName} {(checkpoints ? "ENABLED" : "unavailable")}");

        if (Breadcrumbs) {
            var markers = m_physicalDeviceApi.HasDeviceExtension(
                extensionName: VulkanBufferMarkers.ExtensionName, instance: instance, physicalDeviceHandle: physicalDeviceHandle);

            if (markers) {
                extensions.Add(item: VulkanBufferMarkers.ExtensionName);
            }
            EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: (markers
                ? $"[vulkan] queue breadcrumbs live: each command scope writes its open and close ({VulkanBufferMarkers.ExtensionName}), which a stalled fence wait reads"
                : $"[vulkan] queue breadcrumbs unavailable: the device lacks {VulkanBufferMarkers.ExtensionName}"));
        }

        // A fault's addresses name the objects they fall in only through the instance's address record.
        var addressBindings = (reportsAddresses && SupportsExtensionFeature(extension: VulkanDeviceAddressBindings.ExtensionName, instance: instance, physicalDeviceHandle: physicalDeviceHandle, structureType: VulkanDeviceAddressBindings.FeatureStructureType));

        if (addressBindings) {
            extensions.Add(item: VulkanDeviceAddressBindings.ExtensionName);
            featureStructureTypes.Add(item: VulkanDeviceAddressBindings.FeatureStructureType);
        }
        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[device-fault] {VulkanDeviceAddressBindings.ExtensionName} {(addressBindings ? "ENABLED" : "unavailable")}");
        if (SupportsExtensionFeature(extension: PipelineExecutablePropertiesExtension, instance: instance, physicalDeviceHandle: physicalDeviceHandle, structureType: StructureTypePhysicalDevicePipelineExecutablePropertiesFeaturesKhr)) {
            extensions.Add(item: PipelineExecutablePropertiesExtension);
            featureStructureTypes.Add(item: StructureTypePhysicalDevicePipelineExecutablePropertiesFeaturesKhr);
        }

        if (m_physicalDeviceApi.HasDeviceExtension(
            extensionName: "VK_KHR_external_memory_win32",
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle
        )) {
            extensions.AddRange(collection: ExternalMemoryExtensions);
        }

        if (m_physicalDeviceApi.HasDeviceExtension(
            extensionName: "VK_KHR_external_semaphore_win32",
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle
        )) {
            extensions.AddRange(collection: ExternalSemaphoreExtensions);
        }

        if (!m_physicalDeviceApi.IsExtensionFeatureSupported(
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle,
            structureType: StructureTypePhysicalDeviceTimelineSemaphoreFeatures
        )) {
            throw VulkanResultExtensions.Unavailable(reason: "The Vulkan 1.3 device does not report its required timelineSemaphore feature for queue retirement.");
        }
        featureStructureTypes.Add(item: StructureTypePhysicalDeviceTimelineSemaphoreFeatures);

        var presentTiming = (presents && SupportsPresentTiming(
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle
        ));

        if (presentTiming) {
            extensions.AddRange(collection: PresentTimingExtensions);
            featureStructureTypes.Add(item: StructureTypePhysicalDevicePresentIdFeaturesKhr);
            featureStructureTypes.Add(item: StructureTypePhysicalDevicePresentWaitFeaturesKhr);
        }

        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[present-timing] VK_KHR_present_wait/present_id {(presentTiming
            ? "ENABLED (closed-loop pacing)"
            : "unavailable (open-loop pacing)")}");

        if (presents && m_physicalDeviceApi.HasDeviceExtension(
            extensionName: DisplayTimingExtension,
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle
        )) {
            extensions.Add(item: DisplayTimingExtension);
            EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[present-timing] {DisplayTimingExtension} enabled: the swapchain reads the display's refresh cycle");
        }

        AppendCapabilityFloorFeatures(
            featureStructureTypes: featureStructureTypes,
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle
        );

        if ((optional & GpuOptionalCapabilities.RayQuery) != 0) {
            extensions.AddRange(collection: RayQueryExtensions);
            featureStructureTypes.AddRange(collection: RayQueryFeatureStructureTypes);
        }

        // Each memory block carries the priority its owner was marked with (VulkanMemoryArena), where the device takes one.
        var memoryPriority = SupportsExtensionFeature(extension: MemoryPriorityExtension, instance: instance, physicalDeviceHandle: physicalDeviceHandle, structureType: StructureTypePhysicalDeviceMemoryPriorityFeatures);

        if (memoryPriority) {
            extensions.Add(item: MemoryPriorityExtension);
            featureStructureTypes.Add(item: StructureTypePhysicalDeviceMemoryPriorityFeatures);
        }
        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[memory-priority] {MemoryPriorityExtension} {(memoryPriority ? "ENABLED" : "unavailable")}");

        return (extensions, featureStructureTypes);
    }

    /// <summary>Returns the <c>VkPhysicalDeviceFeatures</c> flag indices a device is created with: the required
    /// <c>shaderSampledImageArrayDynamicIndexing</c>, which the SDF screen shading's indexed screen sources and samplers
    /// need, <c>fragmentStoresAndAtomics</c>, with which the SDF mesh pass's fragments count the texels they write, and
    /// <c>shaderClipDistance</c>, with which the mesh and shadow passes clip a body at a portal's glass, then each
    /// optional feature the device reports.</summary>
    /// <param name="support">The device's base features, one flag per <c>VkPhysicalDeviceFeatures</c> member in
    /// declaration order.</param>
    /// <param name="sparseBuffers">Whether a usable sparse family was selected, enabling both sparse buffer features.</param>
    /// <returns>The flag indices to enable.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="support"/> is <see langword="null"/>.</exception>
    /// <exception cref="GpuDeviceUnavailableException">The device does not report a required feature; the message names
    /// it.</exception>
    public static IReadOnlyList<uint> FeatureIndicesOf(IReadOnlyList<bool> support, bool sparseBuffers = false) {
        ArgumentNullException.ThrowIfNull(argument: support);

        var featureIndices = new List<uint>();

        foreach (var (index, feature, need) in RequiredBaseFeatures) {
            if (
                (index >= support.Count) ||
                !support[((int)index)]
            ) {
                throw VulkanResultExtensions.Unavailable(reason: $"The Vulkan device does not report {feature}, which {need}.");
            }

            featureIndices.Add(item: index);
        }

        foreach (var index in OptionalBaseFeatureIndices) {
            if (
                (index < support.Count) &&
                support[((int)index)]
            ) {
                featureIndices.Add(item: index);
            }
        }

        if (sparseBuffers) {
            if ((support.Count <= SparseResidencyBufferFeatureIndex) || !support[SparseBindingFeatureIndex] || !support[SparseResidencyBufferFeatureIndex]) {
                throw new ArgumentException(message: "Sparse buffers require both sparseBinding and sparseResidencyBuffer.", paramName: nameof(support));
            }
            featureIndices.Add(item: SparseBindingFeatureIndex);
            featureIndices.Add(item: SparseResidencyBufferFeatureIndex);
        }
        return featureIndices;
    }

    private VkQueue CreateQueue(
        VulkanDeviceCommands device,
        uint queueFamilyIndex
    ) {
        var queueHandle = m_logicalDeviceApi.GetDeviceQueue(
            device: device,
            queueFamilyIndex: queueFamilyIndex,
            queueIndex: 0
        );

        if (0 == queueHandle) {
            throw new InvalidOperationException(message: $"vkGetDeviceQueue returned success without a valid queue handle for family index {queueFamilyIndex}.");
        }

        return new VkQueue(
            familyIndex: queueFamilyIndex,
            handle: queueHandle
        );
    }
    /// <summary>Whether the device supports the full present-timing bundle (both extensions AND both features), so the
    /// host pacer can phase-lock to actual present times. Falls back to open-loop pacing when any piece is missing.</summary>
    private bool SupportsPresentTiming(VulkanInstanceCommands instance, nint physicalDeviceHandle) {
        foreach (var extension in PresentTimingExtensions) {
            if (!m_physicalDeviceApi.HasDeviceExtension(
                extensionName: extension,
                instance: instance,
                physicalDeviceHandle: physicalDeviceHandle
            )) {
                return false;
            }
        }

        return (
            m_physicalDeviceApi.IsExtensionFeatureSupported(
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle,
            structureType: StructureTypePhysicalDevicePresentIdFeaturesKhr
        ) &&
            m_physicalDeviceApi.IsExtensionFeatureSupported(
            instance: instance,
            physicalDeviceHandle: physicalDeviceHandle,
            structureType: StructureTypePhysicalDevicePresentWaitFeaturesKhr
        )
        );
    }

    /// <summary>Refuses, by name, a device that cannot bind the grouped binding contract: fewer descriptor sets than
    /// its <see cref="GpuPipelineLayoutDescription.GroupCount"/> groups, or a push-constant range smaller than its
    /// <see cref="GpuPipelineLayoutDescription.PushIndexBytes"/>-byte pushed index. Every supported device reports far
    /// more of each.</summary>
    /// <param name="capabilities">The physical device's capabilities, read before the device is created.</param>
    /// <exception cref="ArgumentNullException"><paramref name="capabilities"/> is <see langword="null"/>.</exception>
    /// <exception cref="GpuDeviceUnavailableException">The device reports fewer descriptor sets or push-constant bytes
    /// than the contract binds; the message names each limit it misses.</exception>
    public static void RequireGroupedBinding(GpuDeviceCapabilities capabilities) {
        ArgumentNullException.ThrowIfNull(argument: capabilities);

        var missing = new List<string>(capacity: 2);

        if (capabilities.MaxBoundDescriptorSets < GpuPipelineLayoutDescription.GroupCount) {
            missing.Add(item: $"maxBoundDescriptorSets is {capabilities.MaxBoundDescriptorSets}, below the {GpuPipelineLayoutDescription.GroupCount} binding groups");
        }
        if (capabilities.MaxPushConstantBytes < GpuPipelineLayoutDescription.PushIndexBytes) {
            missing.Add(item: $"maxPushConstantsSize is {capabilities.MaxPushConstantBytes}, below the {GpuPipelineLayoutDescription.PushIndexBytes}-byte pushed index");
        }
        if (missing.Count != 0) {
            throw VulkanResultExtensions.Unavailable(reason: $"The Vulkan device cannot bind Puck's grouped binding contract: {string.Join(separator: "; ", values: missing)}.");
        }
    }
    /// <summary>Refuses a device whose subgroup support lacks an operation class, or a stage for it, that a shipped module's
    /// <c>GroupNonUniform*</c> capability needs (<see cref="VulkanShaderCapabilities.Enabled"/>).</summary>
    /// <param name="stages">The device's <c>subgroupSupportedStages</c>, as <c>VkShaderStageFlags</c>.</param>
    /// <param name="operations">The device's <c>subgroupSupportedOperations</c>, as <c>VkSubgroupFeatureFlags</c>.</param>
    /// <exception cref="GpuDeviceUnavailableException">An operation class or stage is missing; the message names
    /// each.</exception>
    public static void RequireSubgroupSupport(uint stages, uint operations) {
        var missing = new List<string>();

        foreach (var (requiredStages, requiredOperations, name, need) in RequiredSubgroupSupport) {
            if (((stages & requiredStages) != requiredStages) || ((operations & requiredOperations) != requiredOperations)) {
                missing.Add(item: $"{name}, which {need}");
            }
        }
        if (missing.Count != 0) {
            throw VulkanResultExtensions.Unavailable(reason: $"The Vulkan device does not report {string.Join(separator: "; ", values: missing)}.");
        }
    }
    /// <inheritdoc/>
    public VulkanLogicalDevice Create(
        VulkanInstance instance,
        VkPhysicalDevice physicalDevice
    ) {
        ArgumentNullException.ThrowIfNull(argument: instance);

        // Read before the device exists, so a failing query leaves nothing to destroy.
        var identity = m_physicalDeviceApi.GetDeviceIdentity(
            instance: instance.Commands,
            physicalDeviceHandle: physicalDevice.Handle
        );
        var memoryProfile = m_physicalDeviceApi.GetMemoryProfile(
            instance: instance.Commands,
            physicalDeviceHandle: physicalDevice.Handle
        );
        var memorySegments = m_physicalDeviceApi.GetMemorySegments(
            instance: instance.Commands,
            physicalDeviceHandle: physicalDevice.Handle,
            profile: memoryProfile
        );
        var capabilities = m_physicalDeviceApi.GetDeviceCapabilities(
            instance: instance.Commands,
            physicalDeviceHandle: physicalDevice.Handle
        );

        RequireGroupedBinding(capabilities: capabilities);

        var (subgroupStages, subgroupOperations) = m_physicalDeviceApi.GetSubgroupSupport(
            instance: instance.Commands,
            physicalDeviceHandle: physicalDevice.Handle
        );

        RequireSubgroupSupport(operations: subgroupOperations, stages: subgroupStages);

        var support = m_physicalDeviceApi.GetFeatureSupport(
            instance: instance.Commands,
            physicalDeviceHandle: physicalDevice.Handle
        );
        var queueFamilies = m_physicalDeviceApi.GetQueueFamilies(instance: instance.Commands, physicalDeviceHandle: physicalDevice.Handle);
        var sparseFamily = SparseFamilyOf(support, queueFamilies, physicalDevice.QueueFamilySelection.GraphicsFamilyIndex);
        if (PreferSeparateSparseQueue && sparseFamily.HasValue) {
            foreach (var family in queueFamilies) {
                if (family.Index != physicalDevice.QueueFamilySelection.GraphicsFamilyIndex &&
                    family.QueueCount > 0 && (family.Flags & VkQueueFlags.SparseBinding) != 0) {
                    sparseFamily = family.Index;
                    break;
                }
            }
        }

        capabilities = (capabilities with {
            Backing = (capabilities.Backing ?? GpuBackingSupport.None) | BackingOf(instance: instance.Commands, physicalDeviceHandle: physicalDevice.Handle, support: support, families: queueFamilies),
        }).WithOptional(
            reported: (OptionalOf(instance: instance.Commands, physicalDeviceHandle: physicalDevice.Handle) | (sparseFamily.HasValue ? GpuOptionalCapabilities.MappedBuffers : GpuOptionalCapabilities.None)),
            withheld: Withheld
        );
        // A device the host withholds mapped buffers from enables no sparse feature and asks for no binding queue, so
        // every buffer it creates is contiguous.
        if (!capabilities.Has(required: GpuOptionalCapabilities.MappedBuffers)) { sparseFamily = null; }

        var featureIndices = FeatureIndicesOf(support: support, sparseBuffers: sparseFamily.HasValue);

        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[gpu-optional] {GpuOptionalCapabilitiesSpelling.Of(capabilities: capabilities.Optional)} withheld={GpuOptionalCapabilitiesSpelling.Of(capabilities: capabilities.Withheld)}");
        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[backing] {GpuDeviceCapabilities.BackingSpelling(backing: (capabilities.Backing ?? GpuBackingSupport.None))} sparse.address-space={capabilities.SparseAddressSpaceBytes} storage-buffer.offset-alignment={capabilities.StorageBufferOffsetAlignment}");
        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[backing] sparse-buffer-features={(sparseFamily.HasValue ? "enabled" : "unavailable")} binding-queue-family={(sparseFamily?.ToString(provider: System.Globalization.CultureInfo.InvariantCulture) ?? "none")}");

        var (extensionNames, featureStructureTypes) = ComposeExtensionsAndFeatures(
            instance: instance.Commands,
            physicalDeviceHandle: physicalDevice.Handle,
            optional: capabilities.Optional,
            presents: instance.EnabledExtensions.Contains(value: VulkanInstanceFactory.SurfaceExtension),
            reportsAddresses: (instance.AddressBindings is not null),
            support: support
        );
        var request = new VulkanLogicalDeviceCreateRequest(
            AddressBindings: instance.AddressBindings,
            EnabledFeatureFlags: [],
            EnabledFeatureIndices: featureIndices,
            EnabledFeatureStructureTypes: featureStructureTypes,
            ExtensionNames: extensionNames,
            Instance: instance.Commands,
            MemorySegments: memorySegments,
            PhysicalDevice: physicalDevice,
            Queues: BuildQueues(queueFamilySelection: physicalDevice.QueueFamilySelection, sparseFamily: sparseFamily)
        );
        var result = m_logicalDeviceApi.CreateLogicalDevice(
            device: out var device,
            request: request
        );

        // A driver refusing the device (missing features or extensions, an initialization failure) leaves this host
        // without a usable device.
        result.ThrowIfUnavailable(operation: "vkCreateDevice");

        if (device is null) {
            throw VulkanResultExtensions.Unavailable(reason: "vkCreateDevice returned success without a valid device handle.");
        }

        VulkanPipelineCache? pipelineCache = null;

        // From here the device is live and no owner holds it yet: whatever fails destroys what this call created,
        // the pipeline cache before the device, before the failure propagates.
        try {
            var graphicsQueue = CreateQueue(
                device: device,
                queueFamilyIndex: physicalDevice.QueueFamilySelection.GraphicsFamilyIndex
            );
            var presentQueue = (physicalDevice.QueueFamilySelection.UsesSingleQueueFamily
                ? graphicsQueue
                : CreateQueue(
                    device: device,
                    queueFamilyIndex: physicalDevice.QueueFamilySelection.PresentFamilyIndex
                )
            );

            pipelineCache = VulkanPipelineCache.Create(
                device: device,
                file: GpuPipelineCacheFile.Open(
                    identity: identity,
                    store: m_pipelineCacheStore,
                    work: m_pipelineCacheWork
                ),
                identity: identity
            );

            return new(
                device: device,
                graphicsQueue: graphicsQueue,
                logicalDeviceApi: m_logicalDeviceApi,
                physicalDevice: physicalDevice,
                presentQueue: presentQueue,
                sparseQueue: ((sparseFamily is { } sparse)
                    ? ((sparse == graphicsQueue.FamilyIndex) ? graphicsQueue : ((sparse == presentQueue.FamilyIndex) ? presentQueue : CreateQueue(device: device, queueFamilyIndex: sparse)))
                    : null),
                synchronization: m_synchronization
            ) {
                Capabilities = capabilities,
                Identity = identity,
                MemoryBudgetEnabled = extensionNames.Contains(value: VulkanLogicalDevice.MemoryBudgetExtension),
                MemoryProfile = memoryProfile,
                MemorySegments = memorySegments,
                PipelineCache = pipelineCache,
            };
        } catch {
            pipelineCache?.Dispose();
            m_logicalDeviceApi.DestroyDevice(device: device);
            device.Memory?.EndDevice(device: device.Handle);

            throw;
        }
    }

    /// <summary>Initializes a new instance of the <see cref="VulkanLogicalDeviceFactory"/> class.</summary>
    /// <param name="logicalDeviceApi">The logical-device API used to create the device and retrieve its queues.</param>
    /// <param name="physicalDeviceApi">The physical-device API used to probe optional extension and feature support.</param>
    /// <param name="pipelineCacheWork">The backend's pipeline counts, which every device's pipeline cache adds to.</param>
    /// <param name="pipelineCacheStore">Where each device's pipeline cache lives on disk, or <see langword="null"/> to
    /// keep every cache in memory only.</param>
    /// <param name="synchronization">The fence calls each device's drains use; the native calls when
    /// <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="logicalDeviceApi"/>, <paramref name="physicalDeviceApi"/>
    /// or <paramref name="pipelineCacheWork"/> is <see langword="null"/>.</exception>
    public VulkanLogicalDeviceFactory(
        IVulkanLogicalDeviceApi logicalDeviceApi,
        IVulkanPhysicalDeviceApi physicalDeviceApi,
        GpuPipelineCacheWork pipelineCacheWork,
        GpuPipelineCacheStore? pipelineCacheStore,
        IVulkanFrameSynchronizationApi? synchronization = null
    ) {
        ArgumentNullException.ThrowIfNull(argument: logicalDeviceApi);
        ArgumentNullException.ThrowIfNull(argument: physicalDeviceApi);
        ArgumentNullException.ThrowIfNull(argument: pipelineCacheWork);

        m_logicalDeviceApi = logicalDeviceApi;
        m_physicalDeviceApi = physicalDeviceApi;
        m_pipelineCacheStore = pipelineCacheStore;
        m_pipelineCacheWork = pipelineCacheWork;
        m_synchronization = synchronization;
    }
}
