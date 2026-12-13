using Puck.Abstractions.Waiting;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan.Interop;

/// <summary>
/// Owns the per-frame synchronization primitives — the image-available semaphore, the in-flight fence, and
/// the per-image render-finished semaphores — and destroys them when disposed.
/// </summary>
public sealed class VulkanFrameSynchronization : IDisposable {
    private readonly IVulkanFrameSynchronizationApi m_frameSynchronizationApi;

    private bool m_disposed;
    private nint[] m_renderFinishedSemaphoreHandles;
    // The factory creates this fence signaled. From its first reset only an accepted submit can
    // make it waitable again. The raw handle remains available for destruction after refusal.
    private readonly nint m_inFlightFence;
    private VkResult? m_submission = VkResult.Success;

    /// <summary>Gets the command table of the logical device that owns the primitives.</summary>
    public VulkanDeviceCommands Device { get; }
    /// <summary>Gets the native <c>VkSemaphore</c> handle signaled when an acquired image becomes available, or zero once disposed.</summary>
    public nint ImageAvailableSemaphoreHandle { get; private set; }
    /// <summary>Gets the native <c>VkSemaphore</c> handles signaled when rendering to each swapchain image completes. Empty once disposed.</summary>
    public IReadOnlyList<nint> RenderFinishedSemaphoreHandles => m_renderFinishedSemaphoreHandles;

    /// <summary>Initializes a new instance of the <see cref="VulkanFrameSynchronization"/> class, taking ownership of the supplied synchronization primitives.</summary>
    /// <param name="device">The command table of the logical device that owns the primitives.</param>
    /// <param name="imageAvailableSemaphoreHandle">The native <c>VkSemaphore</c> handle signaled when an acquired image becomes available.</param>
    /// <param name="inFlightFenceHandle">The native <c>VkFence</c> handle signaled when the frame's work completes.</param>
    /// <param name="renderFinishedSemaphoreHandles">The native <c>VkSemaphore</c> handles, one per swapchain image, signaled when rendering completes.</param>
    /// <param name="frameSynchronizationApi">The API used to destroy the primitives and wait on the fence.</param>
    /// <exception cref="ArgumentNullException"><paramref name="device"/>, <paramref name="renderFinishedSemaphoreHandles"/>, or <paramref name="frameSynchronizationApi"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="imageAvailableSemaphoreHandle"/> or <paramref name="inFlightFenceHandle"/> is zero, or <paramref name="renderFinishedSemaphoreHandles"/> is empty or contains a zero handle.</exception>
    public VulkanFrameSynchronization(
        VulkanDeviceCommands device,
        nint imageAvailableSemaphoreHandle,
        nint inFlightFenceHandle,
        nint[] renderFinishedSemaphoreHandles,
        IVulkanFrameSynchronizationApi frameSynchronizationApi
    ) {
        ArgumentNullException.ThrowIfNull(renderFinishedSemaphoreHandles);
        ArgumentNullException.ThrowIfNull(frameSynchronizationApi);

        ArgumentNullException.ThrowIfNull(argument: device);

        VulkanArgument.RequireHandle(
            handle: imageAvailableSemaphoreHandle,
            handleDescription: "image-available semaphore",
            paramName: nameof(imageAvailableSemaphoreHandle)
        );

        VulkanArgument.RequireHandle(
            handle: inFlightFenceHandle,
            handleDescription: "in-flight fence",
            paramName: nameof(inFlightFenceHandle)
        );

        if (
            (renderFinishedSemaphoreHandles.Length == 0) ||
            (Array.IndexOf(
            array: renderFinishedSemaphoreHandles,
            value: ((nint)0)
        ) >= 0)
        ) {
            throw new ArgumentException(
                message: "Vulkan render-finished semaphore handles must be non-empty and non-zero.",
                paramName: nameof(renderFinishedSemaphoreHandles)
            );
        }

        Device = device;
        ImageAvailableSemaphoreHandle = imageAvailableSemaphoreHandle;
        m_inFlightFence = inFlightFenceHandle;
        m_renderFinishedSemaphoreHandles = renderFinishedSemaphoreHandles;
        m_frameSynchronizationApi = frameSynchronizationApi;
    }

    /// <summary>Destroys the owned semaphores and fence. Safe to call more than once.</summary>
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        foreach (var renderFinishedSemaphoreHandle in m_renderFinishedSemaphoreHandles) {
            m_frameSynchronizationApi.DestroySemaphore(
                device: Device,
                semaphoreHandle: renderFinishedSemaphoreHandle
            );
        }

        m_renderFinishedSemaphoreHandles = [];
        m_frameSynchronizationApi.DestroySemaphore(
            device: Device,
            semaphoreHandle: ImageAvailableSemaphoreHandle
        );
        ImageAvailableSemaphoreHandle = 0;
        m_frameSynchronizationApi.DestroyFence(
            device: Device,
            fenceHandle: m_inFlightFence
        );
        m_disposed = true;
    }
    // The caller has already acquired the queue, which can itself throw while flushing a batch.
    // Keep reset, submit and publication together for both the present poll and the frame-ring wait.
    internal VkResult Submit(IVulkanFramePresentationApi api, nint queue, nint command, nint finished) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        m_submission = null;
        m_frameSynchronizationApi.ResetFence(device: Device, fenceHandle: m_inFlightFence)
            .ThrowIfFailed(device: Device, operation: "vkResetFences");
        var result = api.Submit(new VulkanFrameSubmitRequest(
            CommandBufferHandle: command, Device: Device, FenceHandle: m_inFlightFence,
            GraphicsQueueHandle: queue, ImageAvailableSemaphoreHandle: ImageAvailableSemaphoreHandle,
            RenderFinishedSemaphoreHandle: finished
        ));
        m_submission = result;
        return result;
    }
    /// <summary>Waits for an accepted presentation or the initial signaled fence: the frame-ring wait, however long the
    /// device takes (<see cref="VulkanFenceWait.Wait"/>).</summary>
    /// <returns><see cref="VkResult.Success"/> if the fence became signaled, <see cref="VkResult.ErrorDeviceLost"/> if the driver reported the device lost, or another error code.</returns>
    /// <exception cref="ObjectDisposedException">The synchronization object has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The presentation has no signal on the queue.</exception>
    public VkResult WaitForInFlightFence() {
        ThrowUnlessQueued();
        return VulkanFenceWait.Wait(
            api: m_frameSynchronizationApi,
            device: Device,
            fenceHandle: m_inFlightFence
        );
    }
    /// <summary>Waits for an accepted presentation or the initial signaled fence until <paramref name="deadline"/>,
    /// through the wait door (<see cref="VulkanFenceWait.WaitBefore"/>).</summary>
    /// <param name="deadline">When the wait gives up.</param>
    /// <returns><see cref="VkResult.Success"/> if the fence became signaled, <see cref="VkResult.Timeout"/> if the
    /// deadline passed first, <see cref="VkResult.ErrorDeviceLost"/> if the driver reported the device lost, or another
    /// error code.</returns>
    /// <exception cref="ObjectDisposedException">The synchronization object has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The presentation has no signal on the queue.</exception>
    public VkResult WaitForInFlightFence(WaitDeadline deadline) {
        ThrowUnlessQueued();
        return VulkanFenceWait.WaitBefore(
            api: m_frameSynchronizationApi,
            deadline: deadline,
            device: Device,
            fenceHandle: m_inFlightFence,
            reason: in InFlightReason
        );
    }
    /// <summary>Reads whether an accepted presentation or the initial signaled fence has signaled, without
    /// waiting.</summary>
    /// <returns><see cref="VkResult.Success"/> if the fence is signaled, <see cref="VkResult.Timeout"/> if it is not,
    /// <see cref="VkResult.ErrorDeviceLost"/> if the driver reported the device lost, or another error code.</returns>
    /// <exception cref="ObjectDisposedException">The synchronization object has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The presentation has no signal on the queue.</exception>
    public VkResult PollInFlightFence() {
        ThrowUnlessQueued();
        return m_frameSynchronizationApi.WaitForFence(device: Device, fenceHandle: m_inFlightFence, timeout: 0UL);
    }

    private static readonly WaitReason InFlightReason = new(Subsystem: "vulkan", WaitsFor: "the presentation frame's fence");

    private void ThrowUnlessQueued() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        if (m_submission != VkResult.Success) {
            throw new InvalidOperationException($"No queued signal for Vulkan presentation fence 0x{m_inFlightFence:X} (submit {m_submission?.ToString() ?? "did not return"}).");
        }
    }
}
