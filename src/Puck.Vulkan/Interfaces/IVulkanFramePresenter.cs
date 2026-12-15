using Puck.Vulkan.Interop;

namespace Puck.Vulkan.Interfaces;

/// <summary>
/// Runs the per-frame acquire → record → submit → present cycle, translating swapchain lifecycle codes into
/// an actionable <see cref="VulkanFramePresentationOutcome"/> instead of throwing.
/// </summary>
public interface IVulkanFramePresenter {
    /// <summary>Acquires a swapchain image, lets the caller (re)record exactly that
    /// image's command buffer via <paramref name="recordAcquiredImage"/>, then submits
    /// and presents it. The callback runs inside the post-fence-wait window — every
    /// prior submission has retired — so per-buffer recording cannot race the GPU.</summary>
    /// <param name="commandResources">The command pool and per-image command buffers used for the frame.</param>
    /// <param name="frameSynchronization">The fences and semaphores coordinating the frame.</param>
    /// <param name="logicalDevice">The logical device the frame is rendered on.</param>
    /// <typeparam name="TState">The caller's recording state, passed without boxing or a closure.</typeparam>
    /// <param name="state">The draw inputs for this submission.</param>
    /// <param name="recordAcquiredImage">A callback that records the command buffer for the acquired image, given its index.</param>
    /// <param name="swapchain">The swapchain presented to.</param>
    /// <param name="waits">Whether the frame waits, for a bounded time, for its slot's fence and a swapchain image rather
    /// than skipping at once when either is not ready: a frame that must replace what the display shows.</param>
    /// <returns>An outcome describing whether the frame was presented, skipped, or requires swapchain or device recreation.</returns>
    VulkanFramePresentationOutcome Present<TState>(
        VulkanCommandResources commandResources,
        VulkanFrameSynchronization frameSynchronization,
        VulkanLogicalDevice logicalDevice,
        TState state,
        Action<TState, uint> recordAcquiredImage,
        VulkanSwapchain swapchain,
        bool waits = false
    );
    /// <summary>Gets the last display-confirmed present count and its timestamp (in <see cref="System.Diagnostics.Stopwatch"/>
    /// ticks) from closed-loop present-wait timing, for the host pacer to phase-lock to.</summary>
    /// <param name="presentCount">When this returns <see langword="true"/>, the monotonic confirmed-present count.</param>
    /// <param name="presentTimestampTicks">When this returns <see langword="true"/>, the timestamp the present was observed at.</param>
    /// <returns><see langword="true"/> when a usable sample exists; <see langword="false"/> when present timing is unsupported or not yet observed.</returns>
    bool TryGetPresentTiming(out uint presentCount, out long presentTimestampTicks);
    /// <summary>Blocks, through <c>vkWaitForPresentKHR</c>, until at most one present to <paramref name="swapchain"/>
    /// still waits for the display: until the present before the last is visible, or a bound a stalled display cannot
    /// exceed has passed. The wait is the host's pacer wait, through the wait door
    /// (<see cref="Abstractions.Waiting.HostWaits.PaceOn{TSlices}"/>): it services the calling thread's registered work
    /// within <paramref name="serviceFor"/>.</summary>
    /// <param name="logicalDevice">The logical device the swapchain belongs to.</param>
    /// <param name="swapchain">The swapchain presented to.</param>
    /// <param name="serviceFor">The time within which the wait may run the calling thread's registered work; zero or
    /// less runs none.</param>
    /// <returns><see langword="true"/> when that present is visible; <see langword="false"/> when present wait is
    /// unsupported, fewer than two presents reached the swapchain, nothing was presented since the last wait, or the
    /// wait did not succeed.</returns>
    bool TryWaitForPresentQueue(VulkanLogicalDevice logicalDevice, VulkanSwapchain swapchain, TimeSpan serviceFor);
}
