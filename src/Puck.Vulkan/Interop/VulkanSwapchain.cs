using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;

namespace Puck.Vulkan.Interop;

/// <summary>
/// Owns a native swapchain (<c>VkSwapchainKHR</c>) handle, along with the image format and extent it was
/// created with, and destroys it when disposed.
/// </summary>
public sealed unsafe class VulkanSwapchain : IDisposable {
    private readonly IVulkanSwapchainApi m_swapchainApi;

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
    /// <exception cref="ArgumentNullException"><paramref name="device"/> or <paramref name="swapchainApi"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="swapchainHandle"/> is zero.</exception>
    public VulkanSwapchain(
        nint swapchainHandle,
        VulkanDeviceCommands device,
        DisplayOutput output,
        uint imageExtentWidth,
        uint imageExtentHeight,
        uint presentMode,
        IVulkanSwapchainApi swapchainApi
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
    }

    /// <summary>Returns the display's refresh cycle as the presentation engine shows this swapchain's frames
    /// (<c>vkGetRefreshCycleDurationGOOGLE</c>): under Gamescope the panel's live cycle, or the cycle of Steam's frame
    /// limit while one is set. Zero when the device was created without <c>VK_GOOGLE_display_timing</c>, the swapchain
    /// is disposed, or the call fails. Never waits.</summary>
    /// <returns>The cycle, in nanoseconds, or zero.</returns>
    public ulong RefreshCycleNanoseconds() {
        var refreshCycle = Device.GetRefreshCycleDurationGoogle;

        if ((refreshCycle is null) || (Handle == 0)) {
            return 0UL;
        }

        var nanoseconds = 0UL;

        return ((refreshCycle(Device.Handle, Handle, &nanoseconds) == VkResult.Success) ? nanoseconds : 0UL);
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
