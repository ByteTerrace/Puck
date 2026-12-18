using Puck.Abstractions.Gpu;
using Puck.Abstractions.Pacing;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Windowing;
using Puck.Shaders;

namespace Puck.Vulkan.Presentation;

/// <summary>
/// The Vulkan <see cref="ISurfacePresenter"/>: a thin facade over the <see cref="VulkanRenderer"/> (the
/// window and swapchain owner plus the per-frame GPU gate) and its <see cref="SurfaceCompositor"/> (the
/// fullscreen display encode), so the host loop drives Vulkan presentation through the backend-neutral seam
/// without referencing either concrete type. It reports the display's cadence as the presentation engine shows its
/// frames (<see cref="IDisplayTimingInfo"/>, <see cref="VulkanRenderer.RefreshCycle"/>) once the engine has reported one
/// of its own, which under Gamescope is the one live source of a Steam Deck panel's rate and frame limit a game can
/// read; a window that knows its display's timing itself is read first.
/// </summary>
public sealed class VulkanSurfacePresenter : ISurfacePresenter, IPresentSurfaceReadback, IPresentTimingFeedback, ISwapChainPacing, IDeviceLostRecoverable, IDisplayTimingInfo {
    // How many presents pass between two readings of the refresh cycle: about a second at the rates a cycle changes
    // between, which a panel's refresh setting or a frame limit moves by hand.
    private const int RefreshReadPresents = 45;

    private readonly PresentationCapture m_capture;
    private readonly SurfaceCompositor m_compositor;
    private readonly VulkanRenderer m_renderer;
    // The last observed cycle, its version and the presents since it was last read.
    private DisplaySignalTiming m_refreshCycle;
    private ulong m_displayVersion;
    private int m_presentsSinceRefreshRead;

    /// <summary>Initializes a new instance of the <see cref="VulkanSurfacePresenter"/> class.</summary>
    /// <param name="renderer">The window and swapchain owner, whose device services create the lazily armed capture
    /// readback, encoder and shared-surface importer.</param>
    /// <param name="compositor">The fullscreen display-encode compositor.</param>
    /// <param name="pipelines">The composition's pass pipelines, which a capture's display encode is an entry of.</param>
    /// <exception cref="ArgumentNullException"><paramref name="renderer"/>, <paramref name="compositor"/> or
    /// <paramref name="pipelines"/> is <see langword="null"/>.</exception>
    public VulkanSurfacePresenter(VulkanRenderer renderer, SurfaceCompositor compositor, GpuPassPipelineCache pipelines) {
        ArgumentNullException.ThrowIfNull(compositor);
        ArgumentNullException.ThrowIfNull(pipelines);
        ArgumentNullException.ThrowIfNull(renderer);

        m_capture = new PresentationCapture(
            device: renderer,
            directX: false,
            pipelines: pipelines
        );
        m_compositor = compositor;
        m_renderer = renderer;
    }

    /// <inheritdoc/>
    public DisplayOutput? Output => m_renderer.Output;

    /// <inheritdoc/>
    public void Activate(NativeSurfaceBinding binding, uint width, uint height) {
        // The contract is "safe to call repeatedly — each call replaces any previously acquired resources",
        // so release any prior activation before re-acquiring.
        Deactivate();
        m_renderer.Initialize(
            binding: binding,
            height: height,
            width: width
        );
        m_compositor.Initialize();
    }
    /// <inheritdoc/>
    public void BeginFrame(uint width, uint height) {
        m_renderer.BeginFrame(
            height: height,
            width: width
        );
        // Waits only on the presentation ring slot's fence (the present two frames back) instead of draining the
        // whole device, so this frame's CPU production overlaps the previous frame's GPU execution. Per-frame
        // resource reuse is guarded by each SdfWorldTables's own frame ring; this wait bounds host latency to the
        // ring depth. Full drain remains the resize/device-loss/shutdown path (BeginFrame recreation,
        // RecoverFromDeviceLoss, teardown WaitIdle).
        m_renderer.WaitForFrameSlot();
    }
    /// <inheritdoc/>
    /// <remarks>Releases the presentation stack (compositor encode resources, swapchain chain, window surface) but
    /// KEEPS the device alive: the renderer is the published device-context capability, and node resources are
    /// children of its device — a backend switch away from Vulkan must not destroy it under them. The device itself
    /// is torn down once, by the renderer's own container-owned disposal at host shutdown (mirroring the Direct3D 12
    /// presenter, whose Deactivate has always left its device-context singleton alive).
    /// <para>The device's queued presents may read the swapchain and the encode, so the release follows a teardown drain
    /// (<see cref="GpuTeardown"/>): a device drained or proven lost lets them go; one neither by the teardown's deadline
    /// keeps the compositor and the presentation with the device until the process exits.</para></remarks>
    public void Deactivate() {
        if (GpuTeardown.Drain(device: m_renderer) == GpuTeardownOutcome.Kept) {
            GpuTeardown.Keep(closure: m_compositor, owner: "the Vulkan swapchain and its encode");

            return;
        }

        m_capture.Release();
        m_compositor.Dispose();
        m_renderer.ReleasePresentation();
    }
    /// <inheritdoc/>
    public void Dispose() {
        Deactivate();
    }
    /// <inheritdoc/>
    public ulong DisplayConfigurationVersion => m_displayVersion;

    /// <inheritdoc/>
    /// <remarks>Reads every <see cref="RefreshReadPresents"/>th present whether the refresh cycle moved, and moves
    /// <see cref="DisplayConfigurationVersion"/> when it did.</remarks>
    public bool Present(Surface surface) {
        var presented = m_compositor.Blit(surface: surface);

        if (++m_presentsSinceRefreshRead >= RefreshReadPresents) {
            m_presentsSinceRefreshRead = 0;
            // A window with a known signal never queries the presenter. Remember the sample here too, so
            // a constant cycle cannot keep invalidating the window's timing every 45 frames.
            var cycle = m_renderer.RefreshCycle;
            if (cycle != m_refreshCycle) {
                m_refreshCycle = cycle;
                m_displayVersion++;
            }
        }

        return presented;
    }
    /// <inheritdoc/>
    /// <remarks>The signal is the refresh cycle; whether the display refreshes variably it cannot tell.</remarks>
    public DisplayTimingSnapshot QueryDisplayTiming() {
        m_refreshCycle = m_renderer.RefreshCycle;

        return new DisplayTimingSnapshot(Signal: m_refreshCycle, VariableRefresh: VariableRefreshCapabilities.Unknown);
    }
    /// <inheritdoc/>
    /// <remarks>Waits through <c>VK_KHR_present_wait</c> on a FIFO swapchain until the present before the last is
    /// visible, so one frame stays queued behind the display. FIFO presents on every vertical blank and has no sync
    /// interval, so only one refresh per present paces. The present wait has no handle to sleep on beside the thread's
    /// wake, so the wait door blocks on it in short slices and reads the wake between them
    /// (<see cref="Abstractions.Waiting.HostWaits.PaceOn{TSlices}"/>), running the thread's registered work within
    /// <paramref name="serviceFor"/>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="refreshesPerPresent"/> is above
    /// <see cref="ISwapChainPacing.MaxRefreshesPerPresent"/>.</exception>
    public bool TryWaitForFrame(uint refreshesPerPresent, TimeSpan serviceFor) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            other: ISwapChainPacing.MaxRefreshesPerPresent,
            value: refreshesPerPresent
        );

        return (
            (1U == refreshesPerPresent) &&
            m_renderer.TryWaitForPresentQueue(serviceFor: serviceFor)
        );
    }
    /// <inheritdoc/>
    public Surface ReadSurface(Surface surface) => m_capture.ReadSurface(surface: surface);
    /// <inheritdoc/>
    public void RecoverFromDeviceLoss(NativeSurfaceBinding binding, uint width, uint height) {
        // Release the compositor's device-level encode resources on the OLD device BEFORE it is destroyed — they are not
        // swapchain resources, so RecreateDevice would otherwise leave them dangling on the device it destroys (a
        // validation error + crash). The compositor stays subscribed and rebuilds them on the new device at the next
        // BeginFrame's PresentationResourcesRecreated.
        m_capture.Release();
        m_compositor.ReleaseForDeviceLoss();

        // Recreate the lost device IN PLACE on the renderer (keeping object identity so the device-context capability and
        // node references stay valid; nodes + compositor rebuild against the new handle).
        m_renderer.RecreateDevice(
            binding: binding,
            height: height,
            width: width
        );
    }

    /// <inheritdoc/>
    public PresentTimingSample LastPresentTiming =>
        (m_renderer.TryGetPresentTiming(
            presentCount: out var presentCount,
            presentTimestampTicks: out var presentTimestampTicks
        )
            ? new PresentTimingSample(
                PresentCount: presentCount,
                PresentTimestampTicks: presentTimestampTicks
            )
            : PresentTimingSample.Unavailable
        );
}
