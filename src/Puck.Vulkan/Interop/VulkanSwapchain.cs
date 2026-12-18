using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;

namespace Puck.Vulkan.Interop;

/// <summary>
/// Owns a native swapchain (<c>VkSwapchainKHR</c>) handle, along with the image format and extent it was
/// created with, and destroys it when disposed.
/// </summary>
public sealed unsafe class VulkanSwapchain : IDisposable {
    private readonly IVulkanSwapchainApi m_swapchainApi;
    // The refresh cycle the presentation engine answered before this swapchain presented anything, and whether it has
    // answered another since (RefreshCycleNanoseconds).
    private readonly ulong m_beganCycle;
    private bool m_cycleReported;

    private bool m_disposed;

    /// <summary>Gets the command table of the logical device that owns the swapchain.</summary>
    public VulkanDeviceCommands Device { get; }
    /// <summary>Gets the native <c>VkSwapchainKHR</c> handle, or zero once the swapchain has been disposed.</summary>
    public nint Handle { get; private set; }
    /// <summary>Gets the height, in pixels, of the swapchain images.</summary>
    public uint ImageExtentHeight { get; }
    /// <summary>Gets the width, in pixels, of the swapchain images.</summary>
    public uint ImageExtentWidth { get; }
    /// <summary>Gets what the swapchain presents: its images' format and the color space they are encoded in, chosen
    /// by <see cref="Factories.VulkanSwapchainFactory.SelectOutput"/>.</summary>
    public DisplayOutput Output { get; }
    /// <summary>Gets the <c>VkPresentModeKHR</c> the swapchain presents with, one of <see cref="VulkanPresentMode"/>'s
    /// values.</summary>
    public uint PresentMode { get; }

    /// <summary>Initializes a new instance of the <see cref="VulkanSwapchain"/> class, taking ownership of an existing native swapchain handle.</summary>
    /// <param name="swapchainHandle">The native <c>VkSwapchainKHR</c> handle to own.</param>
    /// <param name="device">The command table of the logical device that owns the swapchain.</param>
    /// <param name="output">The format and color space of the swapchain images.</param>
    /// <param name="imageExtentWidth">The width, in pixels, of the swapchain images.</param>
    /// <param name="imageExtentHeight">The height, in pixels, of the swapchain images.</param>
    /// <param name="presentMode">The <c>VkPresentModeKHR</c> the swapchain was created with.</param>
    /// <param name="swapchainApi">The API used to destroy the swapchain on disposal.</param>
    /// <param name="createdRefreshCycle">The refresh cycle the presentation engine answered for the swapchain as it was
    /// created, before anything presented (<see cref="RefreshCycleOf"/>), in nanoseconds, or zero where it answers
    /// none: a placeholder that <see cref="RefreshCycleNanoseconds"/> never reports as the display's.</param>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> or <paramref name="swapchainApi"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="swapchainHandle"/> is zero.</exception>
    public VulkanSwapchain(
        nint swapchainHandle,
        VulkanDeviceCommands device,
        DisplayOutput output,
        uint imageExtentWidth,
        uint imageExtentHeight,
        uint presentMode,
        IVulkanSwapchainApi swapchainApi,
        ulong createdRefreshCycle
    ) {
        ArgumentNullException.ThrowIfNull(argument: swapchainApi);

        VulkanArgument.RequireHandle(
            handle: swapchainHandle,
            handleDescription: "swapchain",
            paramName: nameof(swapchainHandle)
        );

        ArgumentNullException.ThrowIfNull(argument: device);

        Handle = swapchainHandle;
        Device = device;
        Output = output;
        ImageExtentWidth = imageExtentWidth;
        ImageExtentHeight = imageExtentHeight;
        PresentMode = presentMode;
        m_swapchainApi = swapchainApi;
        m_beganCycle = createdRefreshCycle;
    }

    /// <summary>Returns the display's refresh cycle as the presentation engine shows this swapchain's frames
    /// (<c>vkGetRefreshCycleDurationGOOGLE</c>), once the engine has reported one of its own: a cycle other than the one
    /// it answered when the swapchain was created, before anything presented. Until then it answers a placeholder, not
    /// the display's cycle: Gamescope's WSI layer answers a constant 16,666,666 ns until its compositor sends the
    /// window's cycle after a present, and never sends one to a swapchain that falls back to Xwayland
    /// (<c>layer/VkLayer_FROG_gamescope_wsi.cpp</c>, <c>refreshCycle</c>); Mesa's Wayland WSI answers zero until its
    /// first presentation feedback. Under Gamescope the reported cycle is the panel's, or the frame limiter's while one
    /// is set. Zero while no cycle has been reported, when the device was created without <c>VK_GOOGLE_display_timing</c>,
    /// the swapchain is disposed, or the call fails. Never waits.</summary>
    /// <returns>The cycle, in nanoseconds, or zero.</returns>
    public ulong RefreshCycleNanoseconds() {
        var nanoseconds = RefreshCycleOf(device: Device, swapchainHandle: Handle);

        m_cycleReported |= ((nanoseconds != 0UL) && (nanoseconds != m_beganCycle));

        return (m_cycleReported ? nanoseconds : 0UL);
    }
    /// <summary>Returns what <c>vkGetRefreshCycleDurationGOOGLE</c> answers for a swapchain now, placeholder or not.</summary>
    /// <param name="device">The command table of the logical device that owns the swapchain.</param>
    /// <param name="swapchainHandle">The native <c>VkSwapchainKHR</c> handle, or zero.</param>
    /// <returns>The cycle, in nanoseconds, or zero when the device was created without <c>VK_GOOGLE_display_timing</c>,
    /// the handle is zero, or the call fails.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> is <see langword="null"/>.</exception>
    public static ulong RefreshCycleOf(VulkanDeviceCommands device, nint swapchainHandle) {
        ArgumentNullException.ThrowIfNull(argument: device);

        var refreshCycle = device.GetRefreshCycleDurationGoogle;

        if ((refreshCycle is null) || (swapchainHandle == 0)) {
            return 0UL;
        }

        var nanoseconds = 0UL;

        return ((refreshCycle(device.Handle, swapchainHandle, &nanoseconds) == VkResult.Success) ? nanoseconds : 0UL);
    }
    /// <summary>Destroys the owned swapchain handle. Safe to call more than once.</summary>
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        m_swapchainApi.DestroySwapchain(
            device: Device,
            swapchainHandle: Handle
        );
        Handle = 0;
        m_disposed = true;
    }
}
