using Puck.Abstractions.Waiting;
using Puck.Vulkan.Bindings;

namespace Puck.Vulkan.Interop;

/// <summary>
/// The command table of one Vulkan logical device: every device-level entry point Puck calls, resolved once through
/// <c>vkGetDeviceProcAddr</c> when the device is created. Device-level resolution returns the driver's own entry points,
/// so a call through this table skips the loader's dispatch trampoline and costs one field load plus one indirect call.
/// Core entry points are required and resolved eagerly; an extension entry point is <see langword="null"/> when the
/// device was created without its extension, and every caller that can reach it without the extension checks it first.
/// The table lives exactly as long as its device: <see cref="VulkanLogicalDevice"/> owns it, and it is never resolved
/// again or reused for another device.
/// </summary>
public sealed unsafe class VulkanDeviceCommands {
    // Every child carries the command table of the device that made it. Remember the actual drain owner
    // here so even a late release through a buffer API sees the decision made by the launcher or presenter.
    private IGpuDeviceContext? m_teardownOwner;

    /// <summary>Associates this command table with the context that drains its queue, before publication.</summary>
    /// <param name="owner">The renderer or headless device.</param>
    public void TrackTeardown(IGpuDeviceContext owner) {
        ArgumentNullException.ThrowIfNull(owner);
        m_teardownOwner = owner;
    }
    /// <summary>Gets whether the queue may still reference this device's resources after teardown.</summary>
    public bool IsKept => GpuTeardown.IsKept(closure: m_teardownOwner);

    /// <summary>Gets the memory this device sub-allocates its buffers and offscreen images from.</summary>
    public VulkanMemoryArena Arena => (m_arena ??= new VulkanMemoryArena(device: this));
    /// <summary>Gets the creations gate of the logical device that owns this table (<see cref="VulkanLogicalDevice.Hold"/>),
    /// which its destruction closes; set as the logical device takes the table, before any memory is allocated, and
    /// <see langword="null"/> for a table no logical device owns.</summary>
    public ReleaseGate? Creations { get; internal set; }

    private VulkanMemoryArena? m_arena;

    /// <summary>The <c>vkAcquireNextImageKHR</c> entry point; <see langword="null"/> unless <c>VK_KHR_swapchain</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, ulong, nint, nint, out uint, VkResult> AcquireNextImageKhr;
    /// <summary>The <c>vkAllocateCommandBuffers</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkCommandBufferAllocateInfo, nint, VkResult> AllocateCommandBuffers;
    /// <summary>The <c>vkAllocateDescriptorSets</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkDescriptorSetAllocateInfo, nint, VkResult> AllocateDescriptorSets;
    /// <summary>The <c>vkAllocateMemory</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkMemoryAllocateInfo, nint, out nint, VkResult> AllocateMemory;
    /// <summary>The <c>vkBeginCommandBuffer</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkCommandBufferBeginInfo, VkResult> BeginCommandBuffer;
    /// <summary>The <c>vkBindBufferMemory</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, ulong, VkResult> BindBufferMemory;
    /// <summary>The <c>vkBindImageMemory</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, ulong, VkResult> BindImageMemory;
    /// <summary>The <c>vkCmdBeginDebugUtilsLabelEXT</c> entry point; <see langword="null"/> unless <c>VK_EXT_debug_utils</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkDebugUtilsLabelExt, void> CmdBeginDebugUtilsLabelExt;
    /// <summary>The <c>vkCmdBeginRenderPass</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkRenderPassBeginInfo, uint, void> CmdBeginRenderPass;
    /// <summary>The <c>vkCmdBindDescriptorSets</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, nint, uint, uint, nint, uint, nint, void> CmdBindDescriptorSets;
    /// <summary>The <c>vkCmdBindIndexBuffer</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, ulong, uint, void> CmdBindIndexBuffer;
    /// <summary>The <c>vkCmdBindPipeline</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, nint, void> CmdBindPipeline;
    /// <summary>The <c>vkCmdBindVertexBuffers</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, uint, nint, nint, void> CmdBindVertexBuffers;
    /// <summary>The <c>vkCmdBlitImage</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, uint, nint, uint, uint, nint, uint, void> CmdBlitImage;
    /// <summary>The <c>vkCmdClearColorImage</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, uint, nint, uint, nint, void> CmdClearColorImage;
    /// <summary>The <c>vkCmdCopyBuffer</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, uint, nint, void> CmdCopyBuffer;
    /// <summary>The <c>vkCmdCopyBufferToImage</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, uint, uint, nint, void> CmdCopyBufferToImage;
    /// <summary>The <c>vkCmdCopyImage</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, uint, nint, uint, uint, nint, void> CmdCopyImage;
    /// <summary>The <c>vkCmdCopyImageToBuffer</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, uint, nint, uint, nint, void> CmdCopyImageToBuffer;
    /// <summary>The <c>vkCmdDispatch</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, uint, uint, void> CmdDispatch;
    /// <summary>The <c>vkCmdDispatchIndirect</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, ulong, void> CmdDispatchIndirect;
    /// <summary>The <c>vkCmdDraw</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, uint, uint, uint, void> CmdDraw;
    /// <summary>The <c>vkCmdDrawIndexedIndirect</c> entry point, used by the fixed-record fallback.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, ulong, uint, uint, void> CmdDrawIndexedIndirect;

    /// <summary>Gets whether the device enabled several indirect records in one native call.</summary>
    public bool MultiDrawIndirectEnabled { get; }

    /// <summary>The <c>vkCmdDrawIndexed</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, uint, uint, int, uint, void> CmdDrawIndexed;

    /// <summary>The device extension counted indirect draws need, <c>VK_KHR_draw_indirect_count</c>.</summary>
    public const string DrawIndirectCountExtension = "VK_KHR_draw_indirect_count";

    /// <summary>The <c>vkCmdDrawIndexedIndirectCountKHR</c> entry point; <see langword="null"/> unless
    /// <c>VK_KHR_draw_indirect_count</c> is enabled beside <c>multiDrawIndirect</c>.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, ulong, nint, ulong, uint, uint, void> CmdDrawIndexedIndirectCountKhr;
    /// <summary>The <c>vkCmdEndDebugUtilsLabelEXT</c> entry point; <see langword="null"/> unless <c>VK_EXT_debug_utils</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, void> CmdEndDebugUtilsLabelExt;
    /// <summary>The <c>vkCmdEndRenderPass</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, void> CmdEndRenderPass;
    /// <summary>The <c>vkCmdFillBuffer</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, ulong, ulong, uint, void> CmdFillBuffer;
    /// <summary>The <c>vkCmdPipelineBarrier</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, uint, uint, uint, nint, uint, nint, uint, nint, void> CmdPipelineBarrier;
    /// <summary>The <c>vkCmdPushConstants</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, uint, uint, uint, nint, void> CmdPushConstants;
    /// <summary>The <c>vkCmdSetScissor</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, uint, nint, void> CmdSetScissor;
    /// <summary>The <c>vkCmdSetViewport</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, uint, nint, void> CmdSetViewport;
    /// <summary>The <c>vkCreateBuffer</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkBufferCreateInfo, nint, out nint, VkResult> CreateBuffer;
    /// <summary>The <c>vkCreateCommandPool</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkCommandPoolCreateInfo, nint, out nint, VkResult> CreateCommandPool;
    /// <summary>The <c>vkCreateComputePipelines</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, uint, nint, nint, out nint, VkResult> CreateComputePipelines;
    /// <summary>The <c>vkCreateDescriptorPool</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkDescriptorPoolCreateInfo, nint, out nint, VkResult> CreateDescriptorPool;
    /// <summary>The <c>vkCreateDescriptorSetLayout</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkDescriptorSetLayoutCreateInfo, nint, out nint, VkResult> CreateDescriptorSetLayout;
    /// <summary>The <c>vkCreateFence</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkFenceCreateInfo, nint, out nint, VkResult> CreateFence;
    /// <summary>The <c>vkCreateFramebuffer</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkFramebufferCreateInfo, nint, out nint, VkResult> CreateFramebuffer;
    /// <summary>The <c>vkCreateGraphicsPipelines</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, uint, nint, nint, out nint, VkResult> CreateGraphicsPipelines;
    /// <summary>The <c>vkCreateImage</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkImageCreateInfo, nint, out nint, VkResult> CreateImage;
    /// <summary>The <c>vkCreateImageView</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkImageViewCreateInfo, nint, out nint, VkResult> CreateImageView;
    /// <summary>The <c>vkCreatePipelineCache</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkPipelineCacheCreateInfo, nint, out nint, VkResult> CreatePipelineCache;
    /// <summary>The <c>vkCreatePipelineLayout</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkPipelineLayoutCreateInfo, nint, out nint, VkResult> CreatePipelineLayout;
    /// <summary>The <c>vkCreateRenderPass</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkRenderPassCreateInfo, nint, out nint, VkResult> CreateRenderPass;
    /// <summary>The <c>vkCreateSampler</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkSamplerCreateInfo, nint, out nint, VkResult> CreateSampler;
    /// <summary>The <c>vkCreateSemaphore</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkSemaphoreCreateInfo, nint, out nint, VkResult> CreateSemaphore;
    /// <summary>The <c>vkCreateShaderModule</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkShaderModuleCreateInfo, nint, out nint, VkResult> CreateShaderModule;
    /// <summary>The <c>vkCreateSwapchainKHR</c> entry point; <see langword="null"/> unless <c>VK_KHR_swapchain</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkSwapchainCreateInfoKhr, nint, out nint, VkResult> CreateSwapchainKhr;
    /// <summary>The <c>vkDestroyBuffer</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyBuffer;
    /// <summary>The <c>vkDestroyCommandPool</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyCommandPool;
    /// <summary>The <c>vkDestroyDescriptorPool</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyDescriptorPool;
    /// <summary>The <c>vkDestroyDescriptorSetLayout</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyDescriptorSetLayout;
    /// <summary>The <c>vkDestroyDevice</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, void> DestroyDevice;
    /// <summary>The <c>vkDestroyFence</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyFence;
    /// <summary>The <c>vkDestroyFramebuffer</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyFramebuffer;
    /// <summary>The <c>vkDestroyImage</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyImage;
    /// <summary>The <c>vkDestroyImageView</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyImageView;
    /// <summary>The <c>vkDestroyPipeline</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyPipeline;
    /// <summary>The <c>vkDestroyPipelineCache</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyPipelineCache;
    /// <summary>The <c>vkDestroyPipelineLayout</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyPipelineLayout;
    /// <summary>The <c>vkDestroyRenderPass</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyRenderPass;
    /// <summary>The <c>vkDestroySampler</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroySampler;
    /// <summary>The <c>vkDestroySemaphore</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroySemaphore;
    /// <summary>The <c>vkDestroyShaderModule</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroyShaderModule;
    /// <summary>The <c>vkDestroySwapchainKHR</c> entry point; <see langword="null"/> unless <c>VK_KHR_swapchain</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> DestroySwapchainKhr;
    /// <summary>The <c>vkEndCommandBuffer</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, VkResult> EndCommandBuffer;
    /// <summary>The <c>vkFreeMemory</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nint, void> FreeMemory;
    /// <summary>The <c>vkGetBufferMemoryRequirements</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, out VkMemoryRequirements, void> GetBufferMemoryRequirements;
    /// <summary>The <c>vkGetDeviceQueue</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, uint, out nint, void> GetDeviceQueue;
    /// <summary>The <c>vkGetFenceStatus</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, VkResult> GetFenceStatus;
    /// <summary>The <c>vkGetImageMemoryRequirements</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, out VkMemoryRequirements, void> GetImageMemoryRequirements;
    /// <summary>The <c>vkGetMemoryWin32HandleKHR</c> entry point; <see langword="null"/> unless <c>VK_KHR_external_memory_win32</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkMemoryGetWin32HandleInfoKHR, out nint, VkResult> GetMemoryWin32HandleKhr;
    /// <summary>The <c>vkGetMemoryWin32HandlePropertiesKHR</c> entry point; <see langword="null"/> unless <c>VK_KHR_external_memory_win32</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, nint, out VkMemoryWin32HandlePropertiesKHR, VkResult> GetMemoryWin32HandlePropertiesKhr;
    /// <summary>The <c>vkGetSemaphoreCounterValue</c> entry point (core in Vulkan 1.2).</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, out ulong, VkResult> GetSemaphoreCounterValue;
    /// <summary>The <c>vkGetPipelineCacheData</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, nuint*, void*, VkResult> GetPipelineCacheData;
    /// <summary>The <c>vkGetPipelineExecutablePropertiesKHR</c> entry point; <see langword="null"/> unless <c>VK_KHR_pipeline_executable_properties</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, VkPipelineInfoKhr*, uint*, VkPipelineExecutablePropertiesKhr*, VkResult> GetPipelineExecutablePropertiesKhr;
    /// <summary>The <c>vkGetPipelineExecutableStatisticsKHR</c> entry point; <see langword="null"/> unless <c>VK_KHR_pipeline_executable_properties</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, VkPipelineExecutableInfoKhr*, uint*, VkPipelineExecutableStatisticKhr*, VkResult> GetPipelineExecutableStatisticsKhr;
    /// <summary>The <c>vkGetRefreshCycleDurationGOOGLE</c> entry point, whose third argument is the
    /// <c>VkRefreshCycleDurationGOOGLE</c> it fills, one <c>uint64_t</c> of nanoseconds; <see langword="null"/> unless
    /// <c>VK_GOOGLE_display_timing</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, ulong*, VkResult> GetRefreshCycleDurationGoogle;
    /// <summary>The <c>vkGetSwapchainImagesKHR</c> entry point; <see langword="null"/> unless <c>VK_KHR_swapchain</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, ref uint, nint, VkResult> GetSwapchainImagesKhr;
    /// <summary>The <c>vkImportSemaphoreWin32HandleKHR</c> entry point; <see langword="null"/> unless <c>VK_KHR_external_semaphore_win32</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkImportSemaphoreWin32HandleInfoKhr, VkResult> ImportSemaphoreWin32HandleKhr;
    /// <summary>The <c>vkMapMemory</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, ulong, nuint, uint, out nint, VkResult> MapMemory;
    /// <summary>The <c>vkQueuePresentKHR</c> entry point; <see langword="null"/> unless <c>VK_KHR_swapchain</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkPresentInfoKhr, VkResult> QueuePresentKhr;
    /// <summary>The <c>vkQueueSubmit</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, in VkSubmitInfo, nint, VkResult> QueueSubmit;
    /// <summary>The optional <c>vkQueueBindSparse</c> entry point, used only on a sparse-enabled device.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, in VkBindSparseInfo, nint, VkResult> QueueBindSparse;
    /// <summary>The <c>vkResetFences</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, in nint, VkResult> ResetFences;
    /// <summary>The <c>vkSetDebugUtilsObjectNameEXT</c> entry point; <see langword="null"/> unless <c>VK_EXT_debug_utils</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, in VkDebugUtilsObjectNameInfoExt, VkResult> SetDebugUtilsObjectNameExt;
    /// <summary>The <c>vkUnmapMemory</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, void> UnmapMemory;
    /// <summary>The <c>vkUpdateDescriptorSets</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, nint, uint, nint, void> UpdateDescriptorSets;
    /// <summary>The <c>vkWaitForFences</c> entry point.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, uint, in nint, uint, ulong, VkResult> WaitForFences;
    /// <summary>The <c>vkWaitForPresentKHR</c> entry point; <see langword="null"/> unless <c>VK_KHR_present_wait</c> is enabled.</summary>
    public readonly delegate* unmanaged[Cdecl]<nint, nint, ulong, ulong, VkResult> WaitForPresentKhr;

    /// <summary>Gets the timestamp query commands resolved for this device.</summary>
    public VulkanTimestampCommands Timestamps { get; }
    /// <summary>Gets the acceleration-structure commands, or <see langword="null"/> unless the device was created with ray
    /// queries; while they are present every memory block the device allocates carries a device address
    /// (<see cref="VulkanMemoryArena"/>), so any buffer a build reads or writes can be addressed.</summary>
    public VulkanRayCommands? Rays { get; }

    /// <summary>Resolves every entry point of the device identified by <paramref name="deviceHandle"/> through
    /// <paramref name="procedures"/>.</summary>
    /// <param name="deviceHandle">The native <c>VkDevice</c> handle; must be non-zero and must outlive the table.</param>
    /// <param name="procedures">The resolver the entry points are resolved and counted through: the host's, or one
    /// standing in for the driver.</param>
    /// <exception cref="ArgumentException"><paramref name="deviceHandle"/> is zero.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="procedures"/> is <see langword="null"/>.</exception>
    /// <param name="memory">The device's memory counts every allocation made through this table joins, device-local
    /// and host-visible alike, or <see langword="null"/> to count none.</param>
    /// <exception cref="InvalidOperationException">The device does not expose a required core entry point.</exception>
    /// <param name="deviceFaultEnabled">Whether the device was created with deviceFault enabled.</param>
    /// <param name="checkpointsEnabled">Whether the device was created with <see cref="VulkanDeviceCheckpoints.ExtensionName"/>.</param>
    /// <param name="drawIndirectCountEnabled">Whether the device was created with <see cref="DrawIndirectCountExtension"/>;
    /// <see cref="CmdDrawIndexedIndirectCountKhr"/> resolves only then.</param>
    /// <param name="multiDrawIndirectEnabled">Whether the device enabled <c>multiDrawIndirect</c>.</param>
    /// <param name="addressBindings">The instance's address record, when the device was created with
    /// <see cref="VulkanDeviceAddressBindings.ExtensionName"/>; its loss report names the objects its fault addresses fall
    /// in.</param>
    /// <param name="rayQueryEnabled">Whether the device was created with ray queries; <see cref="Rays"/> resolves only
    /// then.</param>
    /// <param name="memoryPriorityEnabled">Whether the device was created with <c>VK_EXT_memory_priority</c> and its
    /// <c>memoryPriority</c> feature; <see cref="MemoryPriorityEnabled"/> reads it.</param>
    /// <param name="bufferMarkersEnabled">Whether the device was created with <see cref="VulkanBufferMarkers.ExtensionName"/>;
    /// <see cref="BufferMarkers"/> writes only then.</param>
    public VulkanDeviceCommands(nint deviceHandle, VulkanProcResolver procedures, GpuDeviceMemoryWork? memory = null, bool deviceFaultEnabled = false, bool checkpointsEnabled = false, bool drawIndirectCountEnabled = false, bool multiDrawIndirectEnabled = false, VulkanDeviceAddressBindings? addressBindings = null, bool rayQueryEnabled = false, bool memoryPriorityEnabled = false, bool bufferMarkersEnabled = false) {
        ArgumentNullException.ThrowIfNull(argument: procedures);

        VulkanArgument.RequireHandle(
            handle: deviceHandle,
            handleDescription: "logical-device",
            paramName: nameof(deviceHandle)
        );

        Handle = deviceHandle;
        MultiDrawIndirectEnabled = multiDrawIndirectEnabled;
        Checkpoints = new VulkanDeviceCheckpoints(device: deviceHandle, enabled: checkpointsEnabled, labels: Labels, procedures: procedures);
        BufferMarkers = new VulkanBufferMarkers(device: deviceHandle, enabled: bufferMarkersEnabled, procedures: procedures);
        AddressBindings = addressBindings;
        Fault = new VulkanDeviceFault(addressBindings: addressBindings, checkpoints: Checkpoints, device: deviceHandle, enabled: deviceFaultEnabled, procedures: procedures);
        Timestamps = new VulkanTimestampCommands(deviceHandle: deviceHandle, procedures: procedures);
        Rays = (rayQueryEnabled ? new VulkanRayCommands(deviceHandle: deviceHandle, procedures: procedures) : null);
        Memory = memory;
        MemoryPriorityEnabled = memoryPriorityEnabled;
        AcquireNextImageKhr = ((delegate* unmanaged[Cdecl]<nint, nint, ulong, nint, nint, out uint, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkAcquireNextImageKHR"u8
        ));
        AllocateCommandBuffers = ((delegate* unmanaged[Cdecl]<nint, in VkCommandBufferAllocateInfo, nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkAllocateCommandBuffers"u8
        ));
        AllocateDescriptorSets = ((delegate* unmanaged[Cdecl]<nint, in VkDescriptorSetAllocateInfo, nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkAllocateDescriptorSets"u8
        ));
        AllocateMemory = ((delegate* unmanaged[Cdecl]<nint, in VkMemoryAllocateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkAllocateMemory"u8
        ));
        BeginCommandBuffer = ((delegate* unmanaged[Cdecl]<nint, in VkCommandBufferBeginInfo, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkBeginCommandBuffer"u8
        ));
        BindBufferMemory = ((delegate* unmanaged[Cdecl]<nint, nint, nint, ulong, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkBindBufferMemory"u8
        ));
        BindImageMemory = ((delegate* unmanaged[Cdecl]<nint, nint, nint, ulong, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkBindImageMemory"u8
        ));
        CmdBeginDebugUtilsLabelExt = ((delegate* unmanaged[Cdecl]<nint, in VkDebugUtilsLabelExt, void>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdBeginDebugUtilsLabelEXT"u8
        ));
        CmdBeginRenderPass = ((delegate* unmanaged[Cdecl]<nint, in VkRenderPassBeginInfo, uint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdBeginRenderPass"u8
        ));
        CmdBindDescriptorSets = ((delegate* unmanaged[Cdecl]<nint, uint, nint, uint, uint, nint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdBindDescriptorSets"u8
        ));
        CmdBindIndexBuffer = ((delegate* unmanaged[Cdecl]<nint, nint, ulong, uint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdBindIndexBuffer"u8
        ));
        CmdBindPipeline = ((delegate* unmanaged[Cdecl]<nint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdBindPipeline"u8
        ));
        CmdBindVertexBuffers = ((delegate* unmanaged[Cdecl]<nint, uint, uint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdBindVertexBuffers"u8
        ));
        CmdBlitImage = ((delegate* unmanaged[Cdecl]<nint, nint, uint, nint, uint, uint, nint, uint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdBlitImage"u8
        ));
        CmdClearColorImage = ((delegate* unmanaged[Cdecl]<nint, nint, uint, nint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdClearColorImage"u8
        ));
        CmdCopyBuffer = ((delegate* unmanaged[Cdecl]<nint, nint, nint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdCopyBuffer"u8
        ));
        CmdCopyBufferToImage = ((delegate* unmanaged[Cdecl]<nint, nint, nint, uint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdCopyBufferToImage"u8
        ));
        CmdCopyImage = ((delegate* unmanaged[Cdecl]<nint, nint, uint, nint, uint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdCopyImage"u8
        ));
        CmdCopyImageToBuffer = ((delegate* unmanaged[Cdecl]<nint, nint, uint, nint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdCopyImageToBuffer"u8
        ));
        CmdDispatch = ((delegate* unmanaged[Cdecl]<nint, uint, uint, uint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdDispatch"u8
        ));
        CmdDispatchIndirect = ((delegate* unmanaged[Cdecl]<nint, nint, ulong, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdDispatchIndirect"u8
        ));
        CmdDraw = ((delegate* unmanaged[Cdecl]<nint, uint, uint, uint, uint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdDraw"u8
        ));
        CmdDrawIndexedIndirect = ((delegate* unmanaged[Cdecl]<nint, nint, ulong, uint, uint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdDrawIndexedIndirect"u8
        ));
        CmdDrawIndexed = ((delegate* unmanaged[Cdecl]<nint, uint, uint, uint, int, uint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdDrawIndexed"u8
        ));
        CmdDrawIndexedIndirectCountKhr = (drawIndirectCountEnabled
            ? ((delegate* unmanaged[Cdecl]<nint, nint, ulong, nint, ulong, uint, uint, void>)procedures.ResolveOptionalDeviceProc(
                deviceHandle: deviceHandle,
                functionName: "vkCmdDrawIndexedIndirectCountKHR"u8
            ))
            : null);
        CmdEndDebugUtilsLabelExt = ((delegate* unmanaged[Cdecl]<nint, void>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdEndDebugUtilsLabelEXT"u8
        ));
        CmdEndRenderPass = ((delegate* unmanaged[Cdecl]<nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdEndRenderPass"u8
        ));
        CmdFillBuffer = ((delegate* unmanaged[Cdecl]<nint, nint, ulong, ulong, uint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdFillBuffer"u8
        ));
        CmdPipelineBarrier = ((delegate* unmanaged[Cdecl]<nint, uint, uint, uint, uint, nint, uint, nint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdPipelineBarrier"u8
        ));
        CmdPushConstants = ((delegate* unmanaged[Cdecl]<nint, nint, uint, uint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdPushConstants"u8
        ));
        CmdSetScissor = ((delegate* unmanaged[Cdecl]<nint, uint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdSetScissor"u8
        ));
        CmdSetViewport = ((delegate* unmanaged[Cdecl]<nint, uint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCmdSetViewport"u8
        ));
        CreateBuffer = ((delegate* unmanaged[Cdecl]<nint, in VkBufferCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateBuffer"u8
        ));
        CreateCommandPool = ((delegate* unmanaged[Cdecl]<nint, in VkCommandPoolCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateCommandPool"u8
        ));
        CreateComputePipelines = ((delegate* unmanaged[Cdecl]<nint, nint, uint, nint, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateComputePipelines"u8
        ));
        CreateDescriptorPool = ((delegate* unmanaged[Cdecl]<nint, in VkDescriptorPoolCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateDescriptorPool"u8
        ));
        CreateDescriptorSetLayout = ((delegate* unmanaged[Cdecl]<nint, in VkDescriptorSetLayoutCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateDescriptorSetLayout"u8
        ));
        CreateFence = ((delegate* unmanaged[Cdecl]<nint, in VkFenceCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateFence"u8
        ));
        CreateFramebuffer = ((delegate* unmanaged[Cdecl]<nint, in VkFramebufferCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateFramebuffer"u8
        ));
        CreateGraphicsPipelines = ((delegate* unmanaged[Cdecl]<nint, nint, uint, nint, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateGraphicsPipelines"u8
        ));
        CreateImage = ((delegate* unmanaged[Cdecl]<nint, in VkImageCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateImage"u8
        ));
        CreateImageView = ((delegate* unmanaged[Cdecl]<nint, in VkImageViewCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateImageView"u8
        ));
        CreatePipelineCache = ((delegate* unmanaged[Cdecl]<nint, in VkPipelineCacheCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreatePipelineCache"u8
        ));
        CreatePipelineLayout = ((delegate* unmanaged[Cdecl]<nint, in VkPipelineLayoutCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreatePipelineLayout"u8
        ));
        CreateRenderPass = ((delegate* unmanaged[Cdecl]<nint, in VkRenderPassCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateRenderPass"u8
        ));
        CreateSampler = ((delegate* unmanaged[Cdecl]<nint, in VkSamplerCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateSampler"u8
        ));
        CreateSemaphore = ((delegate* unmanaged[Cdecl]<nint, in VkSemaphoreCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateSemaphore"u8
        ));
        CreateShaderModule = ((delegate* unmanaged[Cdecl]<nint, in VkShaderModuleCreateInfo, nint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateShaderModule"u8
        ));
        CreateSwapchainKhr = ((delegate* unmanaged[Cdecl]<nint, in VkSwapchainCreateInfoKhr, nint, out nint, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkCreateSwapchainKHR"u8
        ));
        DestroyBuffer = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyBuffer"u8
        ));
        DestroyCommandPool = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyCommandPool"u8
        ));
        DestroyDescriptorPool = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyDescriptorPool"u8
        ));
        DestroyDescriptorSetLayout = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyDescriptorSetLayout"u8
        ));
        DestroyDevice = ((delegate* unmanaged[Cdecl]<nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyDevice"u8
        ));
        DestroyFence = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyFence"u8
        ));
        DestroyFramebuffer = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyFramebuffer"u8
        ));
        DestroyImage = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyImage"u8
        ));
        DestroyImageView = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyImageView"u8
        ));
        DestroyPipeline = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyPipeline"u8
        ));
        DestroyPipelineCache = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyPipelineCache"u8
        ));
        DestroyPipelineLayout = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyPipelineLayout"u8
        ));
        DestroyRenderPass = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyRenderPass"u8
        ));
        DestroySampler = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroySampler"u8
        ));
        DestroySemaphore = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroySemaphore"u8
        ));
        DestroyShaderModule = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroyShaderModule"u8
        ));
        DestroySwapchainKhr = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkDestroySwapchainKHR"u8
        ));
        EndCommandBuffer = ((delegate* unmanaged[Cdecl]<nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkEndCommandBuffer"u8
        ));
        FreeMemory = ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkFreeMemory"u8
        ));
        GetBufferMemoryRequirements = ((delegate* unmanaged[Cdecl]<nint, nint, out VkMemoryRequirements, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetBufferMemoryRequirements"u8
        ));
        GetDeviceQueue = ((delegate* unmanaged[Cdecl]<nint, uint, uint, out nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetDeviceQueue"u8
        ));
        GetFenceStatus = ((delegate* unmanaged[Cdecl]<nint, nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetFenceStatus"u8
        ));
        GetImageMemoryRequirements = ((delegate* unmanaged[Cdecl]<nint, nint, out VkMemoryRequirements, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetImageMemoryRequirements"u8
        ));
        GetMemoryWin32HandleKhr = ((delegate* unmanaged[Cdecl]<nint, in VkMemoryGetWin32HandleInfoKHR, out nint, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetMemoryWin32HandleKHR"u8
        ));
        GetMemoryWin32HandlePropertiesKhr = ((delegate* unmanaged[Cdecl]<nint, uint, nint, out VkMemoryWin32HandlePropertiesKHR, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetMemoryWin32HandlePropertiesKHR"u8
        ));
        GetSemaphoreCounterValue = ((delegate* unmanaged[Cdecl]<nint, nint, out ulong, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetSemaphoreCounterValue"u8
        ));
        GetPipelineCacheData = ((delegate* unmanaged[Cdecl]<nint, nint, nuint*, void*, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetPipelineCacheData"u8
        ));
        GetPipelineExecutablePropertiesKhr = ((delegate* unmanaged[Cdecl]<nint, VkPipelineInfoKhr*, uint*, VkPipelineExecutablePropertiesKhr*, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetPipelineExecutablePropertiesKHR"u8
        ));
        GetPipelineExecutableStatisticsKhr = ((delegate* unmanaged[Cdecl]<nint, VkPipelineExecutableInfoKhr*, uint*, VkPipelineExecutableStatisticKhr*, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetPipelineExecutableStatisticsKHR"u8
        ));
        GetRefreshCycleDurationGoogle = ((delegate* unmanaged[Cdecl]<nint, nint, ulong*, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetRefreshCycleDurationGOOGLE"u8
        ));
        GetSwapchainImagesKhr = ((delegate* unmanaged[Cdecl]<nint, nint, ref uint, nint, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkGetSwapchainImagesKHR"u8
        ));
        ImportSemaphoreWin32HandleKhr = ((delegate* unmanaged[Cdecl]<nint, in VkImportSemaphoreWin32HandleInfoKhr, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkImportSemaphoreWin32HandleKHR"u8
        ));
        MapMemory = ((delegate* unmanaged[Cdecl]<nint, nint, ulong, nuint, uint, out nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkMapMemory"u8
        ));
        QueuePresentKhr = ((delegate* unmanaged[Cdecl]<nint, in VkPresentInfoKhr, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkQueuePresentKHR"u8
        ));
        QueueSubmit = ((delegate* unmanaged[Cdecl]<nint, uint, in VkSubmitInfo, nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkQueueSubmit"u8
        ));
        QueueBindSparse = ((delegate* unmanaged[Cdecl]<nint, uint, in VkBindSparseInfo, nint, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkQueueBindSparse"u8
        ));
        ResetFences = ((delegate* unmanaged[Cdecl]<nint, uint, in nint, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkResetFences"u8
        ));
        SetDebugUtilsObjectNameExt = ((delegate* unmanaged[Cdecl]<nint, in VkDebugUtilsObjectNameInfoExt, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkSetDebugUtilsObjectNameEXT"u8
        ));
        UnmapMemory = ((delegate* unmanaged[Cdecl]<nint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkUnmapMemory"u8
        ));
        UpdateDescriptorSets = ((delegate* unmanaged[Cdecl]<nint, uint, nint, uint, nint, void>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkUpdateDescriptorSets"u8
        ));
        WaitForFences = ((delegate* unmanaged[Cdecl]<nint, uint, in nint, uint, ulong, VkResult>)procedures.ResolveDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkWaitForFences"u8
        ));
        WaitForPresentKhr = ((delegate* unmanaged[Cdecl]<nint, nint, ulong, ulong, VkResult>)procedures.ResolveOptionalDeviceProc(
            deviceHandle: deviceHandle,
            functionName: "vkWaitForPresentKHR"u8
        ));
    }

    /// <summary>Gets the native <c>VkDevice</c> handle whose entry points the table holds.</summary>
    public nint Handle { get; }
    /// <summary>Gets the diagnostics queried only after this device is lost.</summary>
    public VulkanDeviceFault Fault { get; }
    /// <summary>Gets the device's per-pass breadcrumbs, which its device-loss report reads.</summary>
    public VulkanDeviceCheckpoints Checkpoints { get; }
    /// <summary>Gets the device's buffer-marker writes, which its queue's live breadcrumbs record
    /// (<see cref="VulkanLogicalDevice.QueueBreadcrumbs"/>).</summary>
    public VulkanBufferMarkers BufferMarkers { get; }
    /// <summary>Gets the numbers the device's labels are known by in its checkpoints and its queue's breadcrumbs.</summary>
    public GpuLabelTable Labels { get; } = new();
    /// <summary>Gets the instance's address record this device reports its bindings to, which its device-loss report and
    /// its object names feed, or <see langword="null"/> when the device reports none.</summary>
    public VulkanDeviceAddressBindings? AddressBindings { get; }
    /// <summary>Gets the device's memory counts this table's allocations and frees join, device-local and host-visible
    /// alike, or <see langword="null"/> when it counts none.</summary>
    public GpuDeviceMemoryWork? Memory { get; }
    /// <summary>Gets whether the device was created with <c>VK_EXT_memory_priority</c>, so an allocation chains the priority
    /// its owner was marked with (<see cref="GpuDeviceMemoryWork.Priorities"/>).</summary>
    public bool MemoryPriorityEnabled { get; }
    /// <summary>Gets whether the device has been destroyed (<see cref="MarkDestroyed"/>), after which a destroy through
    /// this table calls nothing: a resource its owner releases late, after a device loss tore the device down, no longer
    /// names a live device.</summary>
    public bool IsDestroyed { get; private set; }

    /// <summary>Records that <c>vkDestroyDevice</c> destroyed the device.</summary>
    public void MarkDestroyed() => IsDestroyed = true;
    /// <summary>Destroys or frees one object this device owns through the object type's entry point, skipping a zero
    /// handle. Every <c>vkDestroy*</c> child-object entry point and <c>vkFreeMemory</c> share this shape, and this is
    /// the only zero-handle guard on them: every device-level destroy path calls it without checking first.</summary>
    /// <param name="destroy">The entry point from this table: <see cref="DestroyPipeline"/>, <see cref="FreeMemory"/>, and so on.</param>
    /// <param name="handle">The native handle to release, or zero.</param>
    public void Destroy(delegate* unmanaged[Cdecl]<nint, nint, nint, void> destroy, nint handle) {
        if ((0 != handle) && !IsDestroyed && !IsKept) {
            // The same field value this table resolved, so an address comparison identifies vkFreeMemory.
            if (((nint)destroy) == ((nint)FreeMemory)) {
                _ = Memory?.CountReleased(
                    allocation: handle,
                    device: Handle
                );
            }

            destroy(
                Handle,
                handle,
                0
            );
        }
    }
    /// <summary>Makes one <c>vkAllocateMemory</c> the device's memory ledger admitted first: asks <see cref="Memory"/> for
    /// the allocation at its size, in the segment of the heap its memory type allocates from, which a preferred request
    /// may have taken as a fallback (<see cref="GpuMemorySegments.OfMemoryType"/>); allocates; and counts it in the role
    /// row its role names (<see cref="GpuDeviceMemoryWork.IsDeviceLocal"/>) and that segment, charging the heap's pool.
    /// An allocation the device refuses for want of memory hands its grant back. Swapchain images are never allocated
    /// through this table, so they are never counted.</summary>
    /// <param name="allocateInfo">The allocation, as <c>vkAllocateMemory</c> takes it.</param>
    /// <param name="role">What the allocation is for.</param>
    /// <param name="family">The family that names the whole allocation, for memory one resource holds; <see langword="null"/>
    /// for an arena block, whose placements name their parts (<see cref="GpuDeviceMemoryWork.CountAllocated"/>).</param>
    /// <param name="payer">The family of the resource that prompted the allocation, whose reservation it draws on, or
    /// <see langword="null"/>.</param>
    /// <param name="payerBytes">The bytes of the resource that prompted the allocation.</param>
    /// <returns>The <c>VkDeviceMemory</c>; freeing it through <see cref="FreeMemory"/> through <c>Destroy</c> counts its
    /// release.</returns>
    /// <exception cref="GpuMemoryRefusedException">The account or the device refused the allocation; nothing was
    /// allocated.</exception>
    /// <exception cref="VulkanException">The allocation failed for another reason.</exception>
    /// <exception cref="InvalidOperationException">The device registered no segments with <see cref="Memory"/>.</exception>
    public nint AllocateCounted(in VkMemoryAllocateInfo allocateInfo, GpuMemoryRole role, string? family, string? payer, ulong payerBytes) =>
        AllocateAdmitted(allocateInfo: in allocateInfo, grant: AdmitMemory(bytes: allocateInfo.AllocationSize, family: family, memoryTypeIndex: allocateInfo.MemoryTypeIndex, payer: payer, payerBytes: payerBytes, role: role));
    /// <summary>Asks <see cref="Memory"/> for an allocation's bytes before <see cref="AllocateAdmitted"/> makes it, which
    /// may run on another thread: the first half of <see cref="AllocateCounted"/>.</summary>
    /// <param name="bytes">The allocation's bytes.</param>
    /// <param name="memoryTypeIndex">The memory type it is allocated from.</param>
    /// <param name="role">What the allocation is for.</param>
    /// <param name="family">The family that names the whole allocation, or <see langword="null"/> for an arena
    /// block.</param>
    /// <param name="payer">The family of the resource that prompted the allocation, or <see langword="null"/>.</param>
    /// <param name="payerBytes">The bytes of the resource that prompted the allocation.</param>
    /// <returns>The grant, which <see cref="AllocateAdmitted"/> settles or which is returned unused
    /// (<see cref="GpuMemoryGrant.Return"/>); <see langword="null"/> when no ledger counts the device.</returns>
    /// <exception cref="GpuMemoryRefusedException">The account refused the allocation.</exception>
    /// <exception cref="InvalidOperationException">The device registered no segments with <see cref="Memory"/>.</exception>
    public GpuMemoryGrant? AdmitMemory(ulong bytes, uint memoryTypeIndex, GpuMemoryRole role, string? family, string? payer, ulong payerBytes) => Memory?.Admit(
        bytes: checked((long)bytes),
        device: Handle,
        family: family,
        payer: payer,
        payerBytes: checked((long)payerBytes),
        role: role,
        segment: Memory.SegmentsOf(device: Handle).OfMemoryType(memoryTypeIndex: memoryTypeIndex)
    );
    /// <summary>Allocates device memory <see cref="AdmitMemory"/> admitted and counts it, handing the grant back when the
    /// device refuses: the second half of <see cref="AllocateCounted"/>, safe on any thread.</summary>
    /// <param name="allocateInfo">The allocation, as <c>vkAllocateMemory</c> takes it.</param>
    /// <param name="grant">The grant <see cref="AdmitMemory"/> answered, or <see langword="null"/>.</param>
    /// <returns>The <c>VkDeviceMemory</c>.</returns>
    /// <exception cref="GpuMemoryRefusedException">The device refused the allocation; nothing was allocated.</exception>
    /// <exception cref="VulkanException">The allocation failed for another reason.</exception>
    public nint AllocateAdmitted(in VkMemoryAllocateInfo allocateInfo, GpuMemoryGrant? grant) {
        var result = AllocateMemory(
            Handle,
            in allocateInfo,
            0,
            out var memory
        );

        if ((result is VkResult.ErrorOutOfDeviceMemory or VkResult.ErrorOutOfHostMemory) && (grant is not null)) {
            throw grant.Refuse();
        }
        if (!result.IsSuccess()) { grant?.Return(); }
        result.ThrowIfFailed(device: this, operation: "vkAllocateMemory");
        if (grant is not null) { Memory!.CountAllocated(allocation: memory, grant: grant); }

        return memory;
    }
    /// <summary>Destroys one buffer or image this device owns and then frees the memory bound to it, skipping either
    /// handle when it is zero.</summary>
    /// <param name="destroy">The object type's entry point from this table: <see cref="DestroyBuffer"/> or <see cref="DestroyImage"/>.</param>
    /// <param name="handle">The native handle to destroy, or zero.</param>
    /// <param name="memoryHandle">The native <c>VkDeviceMemory</c> handle bound to it, or zero.</param>
    public void Destroy(delegate* unmanaged[Cdecl]<nint, nint, nint, void> destroy, nint handle, nint memoryHandle) {
        if (IsKept) { return; }
        // A block of the arena is the arena's alone to free: the resource's range goes back to it, and no destroy, late or
        // repeated, frees the block itself. The range goes back BEFORE the handle is destroyed: once destroyed, a creation
        // on another thread may be handed the same handle value, and must find no range still standing under it. A range
        // freed under a resource that is never used again is valid.
        if (m_arena?.Owns(memory: memoryHandle) == true) {
            // The same field value this table resolved, so an address comparison identifies vkDestroyImage.
            if (0 != handle) { _ = m_arena.Release(image: (((nint)destroy) == ((nint)DestroyImage)), resource: handle); }
            Destroy(
                destroy: destroy,
                handle: handle
            );
            return;
        }
        Destroy(
            destroy: destroy,
            handle: handle
        );
        Destroy(
            destroy: FreeMemory,
            handle: memoryHandle
        );
    }
}
