using Puck.Abstractions.Waiting;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;

namespace Puck.Vulkan.Interop;

/// <summary>Blocks the calling thread on a <c>VkFence</c> the GPU signals, through the wait door: until it signals or the
/// driver reports the device lost, however long a slow device takes (<see cref="GpuFenceWait"/>), or until a deadline
/// whose passing its caller handles (<see cref="WaitBefore"/>). Every other fence read polls.</summary>
public static class VulkanFenceWait {
    /// <summary>Waits for a fence to become signaled, a slice at a time, writing a stall line each
    /// <see cref="GpuFenceWait.ReportEvery"/> it goes on.</summary>
    /// <param name="api">The frame synchronization calls.</param>
    /// <param name="device">The device the fence belongs to.</param>
    /// <param name="fenceHandle">The native <c>VkFence</c> handle waited on.</param>
    /// <returns><see cref="VkResult.Success"/> once the fence is signaled; otherwise the error the wait reported, such as
    /// <see cref="VkResult.ErrorDeviceLost"/> when the driver reported the device lost.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="api"/> is <see langword="null"/>.</exception>
    public static VkResult Wait(IVulkanFrameSynchronizationApi api, VulkanDeviceCommands device, nint fenceHandle) {
        ArgumentNullException.ThrowIfNull(argument: api);

        var slices = new FenceSlices(
            api: api,
            device: device,
            fenceHandle: fenceHandle
        );

        GpuFenceWait.Until(fence: ref slices, source: "Puck.Vulkan");

        return slices.Result;
    }
    /// <summary>Waits for a fence to become signaled until <paramref name="deadline"/>, through the wait door as a device
    /// wait (<see cref="HostWaits.OnDevice{TSlices}"/>): a bounded wait whose caller handles the deadline passing, such as
    /// a frame that skips rather than stalls.</summary>
    /// <param name="api">The frame synchronization calls.</param>
    /// <param name="device">The device the fence belongs to.</param>
    /// <param name="fenceHandle">The native <c>VkFence</c> handle waited on.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">When the wait gives up.</param>
    /// <returns><see cref="VkResult.Timeout"/> when the deadline passed first; otherwise what <c>vkWaitForFences</c>
    /// answered.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="api"/> is <see langword="null"/>.</exception>
    public static VkResult WaitBefore(IVulkanFrameSynchronizationApi api, VulkanDeviceCommands device, nint fenceHandle, in WaitReason reason, WaitDeadline deadline) {
        ArgumentNullException.ThrowIfNull(argument: api);

        var slices = new FenceSlices(
            api: api,
            device: device,
            fenceHandle: fenceHandle
        );

        return ((HostWaits.OnDevice(deadline: deadline, reason: in reason, slices: ref slices) == WaitOutcome.Completed)
            ? slices.Result
            : VkResult.Timeout
        );
    }
    /// <summary>Waits for a fence to become signaled for at most <paramref name="slice"/>: one slice of
    /// <see cref="Wait"/>, and the shared fence watcher's wait.</summary>
    /// <param name="api">The frame synchronization calls.</param>
    /// <param name="device">The device the fence belongs to.</param>
    /// <param name="fenceHandle">The native <c>VkFence</c> handle waited on.</param>
    /// <param name="slice">The longest the call blocks; a zero slice polls.</param>
    /// <returns><see cref="VkResult.Timeout"/> when the slice passed first; otherwise what <c>vkWaitForFences</c>
    /// answered.</returns>
    [WaitBinding]
    internal static VkResult WaitSlice(IVulkanFrameSynchronizationApi api, VulkanDeviceCommands device, nint fenceHandle, TimeSpan slice) =>
        api.WaitForFence(
            device: device,
            fenceHandle: fenceHandle,
            timeout: ((ulong)Math.Max(val1: 0L, val2: (slice.Ticks * 100L)))
        );

    // One fence wait's slices: vkWaitForFences bounded by the slice, which answers VK_ERROR_DEVICE_LOST itself when the
    // driver lost the device. Every answer but VK_TIMEOUT ends the wait and is kept for the caller.
    private struct FenceSlices(IVulkanFrameSynchronizationApi api, VulkanDeviceCommands device, nint fenceHandle) : IGpuFenceSlices {
        public VkResult Result;

        public readonly ulong? Completed => null;

        public readonly string Describe() => $"vulkan fence 0x{fenceHandle:X}";
        public bool WaitSlice(TimeSpan slice) {
            Result = VulkanFenceWait.WaitSlice(
                api: api,
                device: device,
                fenceHandle: fenceHandle,
                slice: slice
            );

            return (Result != VkResult.Timeout);
        }
    }
}
