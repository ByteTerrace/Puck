using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan.Tests;

/// <summary>Fence calls over a fake device: one fence, always signaled until <see cref="Lost"/> is set, after which every
/// status and wait reports the device lost. A device built with it drains (<see cref="VulkanLogicalDevice.WaitIdle"/>)
/// without a driver.</summary>
internal sealed class SignaledFences : IVulkanFrameSynchronizationApi {
    /// <summary>Gets or sets whether the device reports itself lost.</summary>
    public bool Lost { get; set; }

    public VkResult CreateFence(VulkanFrameSynchronizationCreateRequest request, out nint fenceHandle) { fenceHandle = 23; return VkResult.Success; }
    public VkResult CreateSemaphore(VulkanFrameSynchronizationCreateRequest request, out nint semaphoreHandle) => throw new NotSupportedException();
    public void DestroyFence(VulkanDeviceCommands device, nint fenceHandle) { }
    public void DestroySemaphore(VulkanDeviceCommands device, nint semaphoreHandle) { }
    public VkResult GetFenceStatus(VulkanDeviceCommands device, nint fenceHandle) => (Lost ? VkResult.ErrorDeviceLost : VkResult.Success);
    public VkResult ResetFence(VulkanDeviceCommands device, nint fenceHandle) => VkResult.Success;
    public VkResult WaitForFence(VulkanDeviceCommands device, nint fenceHandle, ulong timeout) => (Lost ? VkResult.ErrorDeviceLost : VkResult.Success);
}
