using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Abstractions.Presentation;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;
using Xunit;

namespace Puck.Vulkan.Tests;

/// <summary>
/// CONTRACT UNDER TEST: a swapchain reports the display's refresh cycle (<see cref="VulkanSwapchain.RefreshCycleNanoseconds"/>)
/// only once its presentation engine has answered a cycle of its own, other than the one it answered as the swapchain
/// was created. Gamescope's WSI layer answers a constant 16,666,666 ns until its compositor sends the window's cycle
/// after a present, and never sends one to a swapchain that falls back to Xwayland; Mesa's Wayland WSI answers zero
/// until its first presentation feedback. Neither placeholder is a 60 Hz display.
/// </summary>
public sealed unsafe class VulkanRefreshCycleLawTests {
    // What the fake vkGetRefreshCycleDurationGOOGLE answers; the driver is called on the law's own thread.
    [ThreadStatic]
    private static ulong Answer;

    [Fact]
    public void APlaceholderCycleIsNoSignalUntilTheEngineReportsOneOfItsOwn() {
        var device = new VulkanDeviceCommands(17, new VulkanProcResolver(getDeviceProcAddr: &Resolve, getInstanceProcAddr: &Resolve), deviceFaultEnabled: false);

        Answer = 16_666_666UL;
        var created = VulkanSwapchain.RefreshCycleOf(device: device, swapchainHandle: 60);
        var swapchain = new VulkanSwapchain(60, device, default(DisplayOutput), 8, 8, 2, new SwapchainApi(), created);

        Assert.Equal(actual: created, expected: 16_666_666UL);
        Assert.Equal(expected: 0UL, actual: swapchain.RefreshCycleNanoseconds());
        // The compositor sends the panel's 45 Hz, and later a 60 Hz frame limit, which is now the engine's own.
        Answer = 22_222_222UL;
        Assert.Equal(expected: 22_222_222UL, actual: swapchain.RefreshCycleNanoseconds());
        Answer = 16_666_666UL;
        Assert.Equal(expected: 16_666_666UL, actual: swapchain.RefreshCycleNanoseconds());

        Answer = 0UL;
        var wayland = new VulkanSwapchain(61, device, default(DisplayOutput), 8, 8, 2, new SwapchainApi(), VulkanSwapchain.RefreshCycleOf(device: device, swapchainHandle: 61));

        Assert.Equal(expected: 0UL, actual: wayland.RefreshCycleNanoseconds());
        Answer = 11_111_111UL;
        Assert.Equal(expected: 11_111_111UL, actual: wayland.RefreshCycleNanoseconds());
        // A device without the extension answers nothing.
        Assert.Equal(expected: 0UL, actual: VulkanSwapchain.RefreshCycleOf(device: new VulkanDeviceCommands(17, NativeTraps.InertProcedures(), deviceFaultEnabled: false), swapchainHandle: 0));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint Resolve(nint handle, byte* name) => (MemoryMarshal.CreateReadOnlySpanFromNullTerminated(value: name).SequenceEqual(other: "vkGetRefreshCycleDurationGOOGLE"u8)
        ? ((nint)((delegate* unmanaged[Cdecl]<nint, nint, ulong*, VkResult>)&RefreshCycle))
        : NativeTraps.Fatal);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static VkResult RefreshCycle(nint device, nint swapchain, ulong* duration) {
        *duration = Answer;

        return VkResult.Success;
    }

    private sealed class SwapchainApi : IVulkanSwapchainApi {
        public VkResult CreateSwapchain(VulkanSwapchainCreateRequest request, out nint swapchainHandle) => throw new NotSupportedException();
        public void DestroySwapchain(VulkanDeviceCommands device, nint swapchainHandle) { }
    }
}
