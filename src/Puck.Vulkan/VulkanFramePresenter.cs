using System.Diagnostics;
using Puck.Abstractions;
using Puck.Abstractions.Waiting;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan;

/// <summary>
/// The default <see cref="IVulkanFramePresenter"/>: it waits on the in-flight fence, acquires the next
/// swapchain image, invokes the caller's recording callback, submits, and presents, mapping swapchain
/// lifecycle codes to a <see cref="VulkanFramePresentationOutcome"/>. A suboptimal swapchain is still
/// rendered and presented so the image-available semaphore's pending signal is consumed before recreation.
/// </summary>
public sealed class VulkanFramePresenter : IVulkanFramePresenter {
    private const ulong FrameAcquireTimeoutNanoseconds = 0;
    // How long a frame that must replace what the display shows waits for its fence and for an image, each, before it
    // skips: long enough for a presenting display to return an image at any refresh rate it runs, short enough that a
    // display taking none (a hidden FIFO surface never releases one) cannot hold the pump. A skip leaves the replacement
    // owed, and the next frame waits again. A wait budget awaiting measurement on a hidden and an occluded window.
    private const ulong ReplacementWaitNanoseconds = 100_000_000UL;
    private static readonly TimeSpan ReplacementWait = TimeSpan.FromTicks(value: (long)(ReplacementWaitNanoseconds / 100UL));
    // vkWaitForPresentKHR takes the swapchain under external synchronization, so it cannot move off the pump thread that
    // presents. The pump therefore bounds it: the queue wait gives one present at most PresentWaitBudget, the timing
    // sample only polls, and after PresentWaitMissLimit queue waits in a row time out (a present that never displays: an
    // occluded or remoted window, a capture layer) the queue wait only polls too and the pacer's timer paces, until a
    // poll sees a present displayed again. The budget is a wait budget awaiting measurement: the longest a FIFO present
    // takes to display at the slowest refresh a display runs, three refreshes at 60 Hz.
    private const int PresentWaitMissLimit = 4;
    private const ulong PresentWaitPollNanoseconds = 0UL;
    private static readonly TimeSpan PresentWaitBudget = TimeSpan.FromMilliseconds(value: 50);

    private readonly IVulkanFramePresentationApi m_framePresentationApi;

    private long m_lastPresentTimestamp;     // Stopwatch ticks of the last confirmed present; 0 = none
    private ulong m_nextPresentId = 1UL;     // monotonic per-swapchain; 0 is the "no id" sentinel
    private uint m_presentCount;             // monotonic confirmed-present count (the pacer's "new present" signal)
    private VulkanDeviceCommands? m_presentWaitResolvedForDevice; // the device table m_presentWaitSupported was resolved for; null = none yet
    // Closed-loop present timing (VK_KHR_present_wait). All accessed only on the single pump thread that presents.
    private bool? m_presentWaitSupported;    // resolved per-device (re-resolved when m_presentWaitResolvedForDevice changes); null = not yet probed
    private ulong m_priorPresentId;          // the id queued last frame; 0 = none yet
    private ulong m_priorPriorPresentId;     // the id queued TWO frames back, waited on this frame (the frame-ring mirror); 0 = none yet
    private ulong m_lastWaitedPresentId;     // the id TryWaitForPresentQueue last waited for; 0 = none yet
    private int m_presentWaitMisses;         // queue waits in a row that timed out; at PresentWaitMissLimit the queue wait only polls
    private nint m_priorSwapchainHandle;     // present ids are per-swapchain, so the counter resets when this changes

    private static bool IsFrameUnavailable(VkResult result) {
        return (result is VkResult.NotReady
            or VkResult.Timeout);
    }
    private static bool NeedsPresentationResourceRecreate(VkResult result) {
        return (result is VkResult.ErrorOutOfDateKhr
            or VkResult.SuboptimalKhr);
    }
    private static bool NeedsVulkanReset(VkResult result, VulkanDeviceCommands device) {
        if (result == VkResult.ErrorDeviceLost) { EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: device.Fault.ReadAfterDeviceLoss()); }
        return (result is VkResult.ErrorDeviceLost
            or VkResult.ErrorSurfaceLostKhr);
    }
    // An unexpected hard error (the extension misbehaving, or a wiring bug surfacing on a present_wait-capable driver)
    // stops present-wait for the session and surfaces the code; a timeout or a swapchain status code only misses.
    private void DisableOnHardError(VulkanDeviceCommands device, VkResult result) {
        if (
            (result is VkResult.Success or VkResult.Timeout) ||
            NeedsVulkanReset(device: device, result: result) ||
            NeedsPresentationResourceRecreate(result: result)
        ) {
            return;
        }

        m_presentWaitSupported = false;

        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[present-timing] vkWaitForPresentKHR returned {result}; disabling closed-loop present timing for this session (open-loop pacing).");
    }
    // Polls whether the present TWO frames back has displayed, timestamps it if so, then advances the ids. Two back, not
    // one, mirrors the presentation frame ring: with two presents in flight the prior present displays only after the
    // current frame's GPU work drains, while the N−2 present has displayed by now in the steady state. The sample never
    // waits; the queue wait is the one place the pump gives a present time.
    private void RecordPresentTiming(VulkanDeviceCommands device, nint swapchainHandle) {
        if (m_priorPriorPresentId != 0UL) {
            var waitResult = m_framePresentationApi.WaitForPresent(
                device: device,
                presentId: m_priorPriorPresentId,
                swapchainHandle: swapchainHandle,
                timeoutNanoseconds: PresentWaitPollNanoseconds
            );

            if (waitResult == VkResult.Success) {
                m_lastPresentTimestamp = Stopwatch.GetTimestamp();

                unchecked {
                    m_presentCount++;
                }
            }

            DisableOnHardError(device: device, result: waitResult);
        }

        m_priorPriorPresentId = m_priorPresentId;
        m_priorPresentId = m_nextPresentId;

        unchecked {
            m_nextPresentId++;

            if (m_nextPresentId == 0UL) {
                m_nextPresentId = 1UL; // never reuse the "no id" sentinel
            }
        }
    }

    /// <inheritdoc/>
    /// <exception cref="ArgumentNullException">Any argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The acquired image index does not map to a recorded command buffer or a render-finished semaphore.</exception>
    /// <exception cref="VulkanException">A native command failed with a result that is neither a success nor a recognized swapchain lifecycle code.</exception>
    public VulkanFramePresentationOutcome Present<TState>(
        VulkanCommandResources commandResources,
        VulkanFrameSynchronization frameSynchronization,
        VulkanLogicalDevice logicalDevice,
        TState state,
        Action<TState, uint> recordAcquiredImage,
        VulkanSwapchain swapchain,
        bool waits = false
    ) {
        ArgumentNullException.ThrowIfNull(commandResources);
        ArgumentNullException.ThrowIfNull(frameSynchronization);
        ArgumentNullException.ThrowIfNull(logicalDevice);
        ArgumentNullException.ThrowIfNull(recordAcquiredImage);
        ArgumentNullException.ThrowIfNull(swapchain);

        var waitResult = (waits
            ? frameSynchronization.WaitForInFlightFence(deadline: WaitDeadline.In(budget: ReplacementWait))
            : frameSynchronization.PollInFlightFence()
        );

        if (IsFrameUnavailable(result: waitResult)) {
            return VulkanFramePresentationOutcome.FromResult(result: VulkanFramePresentationResult.Skipped);
        }

        if (NeedsVulkanReset(device: logicalDevice.Commands, result: waitResult)) {
            return VulkanFramePresentationOutcome.FromResult(result: VulkanFramePresentationResult.ResetVulkanResources);
        }

        if (NeedsPresentationResourceRecreate(result: waitResult)) {
            return VulkanFramePresentationOutcome.FromResult(result: VulkanFramePresentationResult.RecreatePresentationResources);
        }

        waitResult.ThrowIfFailed(device: logicalDevice.Commands, operation: "vkWaitForFences");

        var acquireRequest = new VulkanFrameAcquireRequest(
            Device: logicalDevice.Commands,
            ImageAvailableSemaphoreHandle: frameSynchronization.ImageAvailableSemaphoreHandle,
            InFlightFenceHandle: 0,
            SwapchainHandle: swapchain.Handle
        );
        // A frame that must replace what the display shows waits for an image as it waits for its fence: through the door,
        // a slice at a time, at most ReplacementWait and on the pump no more than the iteration's allowance leaves; any
        // other frame only polls.
        VkResult acquireResult;
        uint imageIndex;

        if (waits) {
            var acquire = new AcquireSlices(api: m_framePresentationApi, request: acquireRequest);

            // A deadline that passes first acquired nothing: the frame skips, as a timed-out acquire's does.
            (acquireResult, imageIndex) = ((HostWaits.Wait(deadline: WaitDeadline.In(budget: ReplacementWait), reason: in AcquireReason, slices: ref acquire) == WaitOutcome.Completed)
                ? (acquire.Result, acquire.ImageIndex)
                : (VkResult.Timeout, 0U));
        } else {
            acquireResult = m_framePresentationApi.AcquireNextImage(
                imageIndex: out imageIndex,
                request: acquireRequest,
                timeoutNanoseconds: FrameAcquireTimeoutNanoseconds
            );
        }

        if (IsFrameUnavailable(result: acquireResult)) {
            return VulkanFramePresentationOutcome.FromResult(result: VulkanFramePresentationResult.Skipped);
        }

        if (NeedsVulkanReset(device: logicalDevice.Commands, result: acquireResult)) {
            return VulkanFramePresentationOutcome.FromResult(result: VulkanFramePresentationResult.ResetVulkanResources);
        }

        // VK_ERROR_OUT_OF_DATE_KHR acquires nothing and leaves no pending semaphore
        // signal, so the recreate path may destroy the sync objects immediately.
        // VK_SUBOPTIMAL_KHR is a SUCCESS code: the image IS acquired and the
        // image-available semaphore HAS a pending signal operation that only this
        // frame's submit can consume — abandoning here would let the recreate path
        // destroy the semaphore with the signal still pending
        // (VUID-vkDestroySemaphore-semaphore-01137). Render and present the suboptimal
        // frame instead; the present reports SUBOPTIMAL again and recreation routes
        // from the present outcome, after the submit has consumed the wait.
        if (acquireResult == VkResult.ErrorOutOfDateKhr) {
            return VulkanFramePresentationOutcome.FromResult(result: VulkanFramePresentationResult.RecreatePresentationResources);
        }

        acquireResult.ThrowIfFailed(device: logicalDevice.Commands, operation: "vkAcquireNextImageKHR");

        if (imageIndex >= commandResources.CommandBufferHandles.Count) {
            throw new InvalidOperationException(message: "vkAcquireNextImageKHR returned an image index that does not map to a recorded command buffer.");
        }

        if (imageIndex >= frameSynchronization.RenderFinishedSemaphoreHandles.Count) {
            throw new InvalidOperationException(message: "vkAcquireNextImageKHR returned an image index that does not map to a render-finished semaphore.");
        }

        // The lazy-record seam: the fence wait above proved every prior submission
        // retired, so only NOW — knowing which image was acquired — does the acquired
        // image's command buffer get (re)recorded, and only that one. The fence reset
        // stays below so a recording failure leaves the fence signaled for the
        // recovery paths' teardown waits.
        recordAcquiredImage(state, imageIndex);

        // The render-finished semaphore is the acquired IMAGE's: vkQueuePresentKHR's wait
        // on it is not fence-observable, so it may only be reused once the presentation
        // engine hands this image back through a future acquire.
        using var attribution = GpuQueueWork.Attribute(category: GpuQueueCategory.Present);
        var renderFinishedSemaphoreHandle = frameSynchronization.RenderFinishedSemaphoreHandles[((int)imageIndex)];
        var submitResult = frameSynchronization.Submit(
            api: m_framePresentationApi,
            command: commandResources.CommandBufferHandles[((int)imageIndex)],
            queue: logicalDevice.GraphicsQueue.Handle,
            finished: renderFinishedSemaphoreHandle
        );

        if (NeedsVulkanReset(device: logicalDevice.Commands, result: submitResult)) {
            return VulkanFramePresentationOutcome.FromResult(result: VulkanFramePresentationResult.ResetVulkanResources);
        }

        if (NeedsPresentationResourceRecreate(result: submitResult)) {
            return VulkanFramePresentationOutcome.FromResult(result: VulkanFramePresentationResult.RecreatePresentationResources);
        }

        submitResult.ThrowIfFailed(device: logicalDevice.Commands, operation: "vkQueueSubmit");

        // Closed-loop present timing (only when VK_KHR_present_wait is enabled): tag this present with a monotonic id;
        // a zero id leaves the present unchanged. Present ids are per-swapchain, so reset the counter when it changes.
        var device = logicalDevice.Commands;

        // Present-wait support is a property of the device, so it is re-probed whenever the device's command table
        // changes. The comparison is by table identity, so a new device that reuses a destroyed device's handle value
        // still re-probes. A self-disable below sets the flag false for the rest of that device's lifetime.
        if (!ReferenceEquals(
            objA: device,
            objB: m_presentWaitResolvedForDevice
        )) {
            m_presentWaitSupported = m_framePresentationApi.SupportsPresentWait(device: device);
            m_presentWaitResolvedForDevice = device;
            m_priorPresentId = 0UL;
            m_priorPriorPresentId = 0UL;
            m_lastWaitedPresentId = 0UL;
            m_presentWaitMisses = 0;
            m_nextPresentId = 1UL;
        }

        if (swapchain.Handle != m_priorSwapchainHandle) {
            m_priorSwapchainHandle = swapchain.Handle;
            m_priorPresentId = 0UL;
            m_priorPriorPresentId = 0UL;
            m_lastWaitedPresentId = 0UL;
            m_nextPresentId = 1UL;
        }

        var presentId = ((m_presentWaitSupported == true)
            ? m_nextPresentId
            : 0UL
        );
        var presentRequest = new VulkanPresentRequest(
            Device: device,
            ImageIndex: imageIndex,
            PresentId: presentId,
            PresentQueueHandle: logicalDevice.PresentQueue.Handle,
            RenderFinishedSemaphoreHandle: renderFinishedSemaphoreHandle,
            SwapchainHandle: swapchain.Handle
        );
        var presentResult = m_framePresentationApi.Present(request: presentRequest);

        if (NeedsVulkanReset(device: logicalDevice.Commands, result: presentResult)) {
            return VulkanFramePresentationOutcome.FromResult(result: VulkanFramePresentationResult.ResetVulkanResources);
        }

        if (NeedsPresentationResourceRecreate(result: presentResult)) {
            return VulkanFramePresentationOutcome.FromResult(result: VulkanFramePresentationResult.RecreatePresentationResources);
        }

        presentResult.ThrowIfFailed(device: logicalDevice.Commands, operation: "vkQueuePresentKHR");

        if (presentId != 0UL) {
            RecordPresentTiming(
                device: device,
                swapchainHandle: swapchain.Handle
            );
        }

        return VulkanFramePresentationOutcome.Presented(imageIndex: imageIndex);
    }
    /// <inheritdoc/>
    /// <exception cref="ArgumentNullException"><paramref name="logicalDevice"/> or <paramref name="swapchain"/> is <see langword="null"/>.</exception>
    public bool TryWaitForPresentQueue(VulkanLogicalDevice logicalDevice, VulkanSwapchain swapchain, TimeSpan serviceFor) {
        ArgumentNullException.ThrowIfNull(logicalDevice);
        ArgumentNullException.ThrowIfNull(swapchain);

        // The present before the last: one frame stays queued behind the display, so the next frame's CPU work overlaps
        // the GPU work of the frame just presented.
        var presentId = m_priorPriorPresentId;

        if (
            (m_presentWaitSupported != true) ||
            !ReferenceEquals(objA: logicalDevice.Commands, objB: m_presentWaitResolvedForDevice) ||
            (swapchain.Handle != m_priorSwapchainHandle) ||
            (presentId == 0UL) ||
            (presentId == m_lastWaitedPresentId)
        ) {
            return false;
        }

        m_lastWaitedPresentId = presentId;

        var fellBack = (m_presentWaitMisses >= PresentWaitMissLimit);
        var wait = new PresentSlices(
            api: m_framePresentationApi,
            device: logicalDevice.Commands,
            presentId: presentId,
            swapchainHandle: swapchain.Handle
        );

        // The bounded wait is the host's pacer wait, through the wait door: it services the pump's registered work while the
        // display holds the present back, as Direct3D 12's wait on its frame-latency waitable does. A fallen-back wait
        // only polls.
        if (fellBack) {
            _ = wait.WaitSlice(slice: TimeSpan.Zero);
        } else {
            _ = HostWaits.PaceOn(
                budget: PresentWaitBudget,
                serviceFor: serviceFor,
                slices: ref wait,
                time: TimeProvider.System
            );
        }

        var waitResult = wait.Result;

        if (waitResult == VkResult.Success) {
            if (fellBack) {
                EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: "[present-timing] a present displayed again; the swapchain paces the pump.");
            }

            m_presentWaitMisses = 0;

            return true;
        }

        if (!fellBack && (waitResult == VkResult.Timeout) && (PresentWaitMissLimit == ++m_presentWaitMisses)) {
            EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"[present-timing] {PresentWaitMissLimit} presents in a row did not display within {PresentWaitBudget.TotalMilliseconds:0} ms; the pacer paces the pump until one does.");
        }

        DisableOnHardError(device: logicalDevice.Commands, result: waitResult);

        return false;
    }
    /// <inheritdoc/>
    public bool TryGetPresentTiming(out uint presentCount, out long presentTimestampTicks) {
        presentCount = m_presentCount;
        presentTimestampTicks = m_lastPresentTimestamp;

        return (m_lastPresentTimestamp > 0L);
    }

    /// <summary>Initializes a new instance of the <see cref="VulkanFramePresenter"/> class.</summary>
    /// <param name="framePresentationApi">The API used to acquire, submit, and present frames.</param>
    /// <exception cref="ArgumentNullException"><paramref name="framePresentationApi"/> is <see langword="null"/>.</exception>
    public VulkanFramePresenter(IVulkanFramePresentationApi framePresentationApi) {
        ArgumentNullException.ThrowIfNull(framePresentationApi);

        m_framePresentationApi = framePresentationApi;
    }

    private static readonly WaitReason AcquireReason = new(Subsystem: "vulkan", WaitsFor: "the presentation engine to release a swapchain image");

    // One image acquisition's slices for the wait door: vkAcquireNextImageKHR bounded by the slice. A slice that times
    // out acquires nothing (VK_TIMEOUT, or VK_NOT_READY for a zero slice), so the next may try again; every other answer
    // ends the wait and is kept for the caller with the image it acquired.
    private struct AcquireSlices(IVulkanFramePresentationApi api, VulkanFrameAcquireRequest request) : IWaitSlices {
        public uint ImageIndex;
        public VkResult Result = VkResult.Timeout;

        public bool WaitSlice(TimeSpan slice) {
            Result = api.AcquireNextImage(
                imageIndex: out ImageIndex,
                request: request,
                timeoutNanoseconds: ((ulong)Math.Max(val1: 0L, val2: (slice.Ticks * 100L)))
            );

            return !IsFrameUnavailable(result: Result);
        }
    }
    // One present wait's slices for the wait door: vkWaitForPresentKHR bounded by the slice. Every answer but VK_TIMEOUT
    // ends the wait and is kept for the caller.
    private struct PresentSlices(IVulkanFramePresentationApi api, VulkanDeviceCommands device, nint swapchainHandle, ulong presentId) : IWaitSlices {
        public VkResult Result = VkResult.Timeout;

        public bool WaitSlice(TimeSpan slice) {
            Result = api.WaitForPresent(
                device: device,
                presentId: presentId,
                swapchainHandle: swapchainHandle,
                timeoutNanoseconds: ((ulong)Math.Max(val1: 0L, val2: (slice.Ticks * 100L)))
            );

            return (Result != VkResult.Timeout);
        }
    }
}
