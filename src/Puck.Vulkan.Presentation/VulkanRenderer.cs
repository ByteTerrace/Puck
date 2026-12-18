using System.Diagnostics;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Windowing;
using Puck.Assets;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;

namespace Puck.Vulkan.Presentation;

/// <summary>
/// A generic, window-bound frame orchestrator: it boots the Vulkan instance/surface/device for a native
/// window and owns the swapchain lifecycle (swapchain, render pass, framebuffers, command buffers and
/// synchronization), recreating them on resize. It knows nothing about <em>what</em> is drawn — callers
/// build their own pipelines against <see cref="RenderPass"/>/<see cref="Swapchain"/> (rebuilding them
/// when <see cref="PresentationResourcesRecreated"/> fires) and hand <see cref="Present"/> the draw
/// commands plus the pipelines they reference. Single-thread affine: create and drive it on the window's
/// pump thread.
/// </summary>
public sealed class VulkanRenderer(
    VulkanRendererOptions options,
    PresentationOptions presentationOptions,
    PresentationWork presentation,
    IVulkanInstanceFactory instanceFactory,
    IVulkanSurfaceFactory surfaceFactory,
    IVulkanPhysicalDeviceSelector physicalDeviceSelector,
    IVulkanLogicalDeviceFactory logicalDeviceFactory,
    IVulkanSwapchainSupportApi swapchainSupportApi,
    IVulkanSwapchainFactory swapchainFactory,
    IVulkanRenderPassFactory renderPassFactory,
    IVulkanFramebufferSetFactory framebufferSetFactory,
    IVulkanCommandResourcesFactory commandResourcesFactory,
    IVulkanFrameSynchronizationFactory frameSynchronizationFactory,
    IVulkanFramePresenter framePresenter,
    IVulkanCommandBufferRecorder commandBufferRecorder,
    IVulkanPhysicalDeviceApi physicalDeviceApi,
    Func<IVulkanDeviceContext, GpuDeviceServices> createServices,
    GpuDeviceMemoryWork? memory = null
) : IDisposable, IVulkanDeviceContext, IGpuDeviceContext {
    /// <summary>The presentation frame-ring depth: how many presented frames may be in flight before
    /// <see cref="WaitForFrameSlot"/> blocks. Each slot owns a full <see cref="VulkanFrameSynchronization"/>
    /// (its own image-available semaphore and in-flight fence; the per-image render-finished semaphores ride
    /// along), so two presents can be pending without reusing a semaphore that still has a queued wait. Matches
    /// the node-side <c>SdfWorldTables.FrameRingSize</c> — the engine ring guards resource reuse, this ring
    /// bounds host latency.</summary>
    private const int PresentFrameRingSize = 2;

    private long? m_adapterLuid;
    private VulkanLogicalDevice? m_device;
    // Set while RecreateDevice has torn the chain down and not yet built it again, so a read of Device without a device
    // reports the loss (DeviceLostException) rather than a renderer that was never initialized.
    private bool m_recovering;
    private GpuDeviceServices? m_services;
    private int m_frameSlot;
    private VulkanFramebufferSet? m_framebufferSet;
    private uint m_height;
    private VulkanInstance? m_instance;
    private bool m_needsRecreate;
    private VkPhysicalDevice m_physicalDevice;
    private VulkanRenderPass? m_renderPass;
    private VulkanSurface? m_surface;
    private VulkanSwapchain? m_swapchain;
    private uint m_width;

    // Per RING SLOT (like m_synchronizations): a slot's per-image command buffers are only re-recorded after
    // WaitForFrameSlot proved that slot's previous present retired — sharing one set across slots let an acquired
    // image's buffer be re-recorded while its prior blit (the OTHER slot's present) was still executing
    // (VUID-vkBeginCommandBuffer-commandBuffer-00049, caught by the validation layer under VRR present churn).
    private readonly VulkanCommandResources?[] m_commandResources = new VulkanCommandResources?[PresentFrameRingSize];
    private readonly VulkanFrameSynchronization?[] m_synchronizations = new VulkanFrameSynchronization?[PresentFrameRingSize];

    /// <summary>Raised after the swapchain-dependent resources are (re)created — on the first frame and
    /// after every resize. Callers rebuild any pipelines or descriptor sets bound to
    /// <see cref="RenderPass"/>/<see cref="Swapchain"/> here.</summary>
    public event Action? PresentationResourcesRecreated;

    // The DXGI-comparable adapter LUID (VkPhysicalDeviceIDProperties) — the identity a Direct3D 12/11 device is
    // created on so shared textures cross the API boundary on this same physical adapter. Zero before initialization
    // or on a driver without the device-ID query (cross-API sharing then unavailable); cached after the first read.
    long IGpuDeviceContext.AdapterLuid => (((m_instance is not null) && (0 != m_physicalDevice.Handle))
        ? (m_adapterLuid ??= physicalDeviceApi.GetDeviceLuid(
            instance: m_instance.Commands,
            physicalDeviceHandle: m_physicalDevice.Handle
        ))
        : 0L
    );
    // Read from the physical device when the logical device is created; null without a device.
    GpuDeviceIdentity? IGpuDeviceContext.Identity => m_device?.Identity;
    GpuDeviceCapabilities? IGpuDeviceContext.Capabilities => m_device?.Capabilities;
    // Read with the identity; the default profile, which reports nothing, without a device.
    GpuMemoryProfile IGpuDeviceContext.MemoryProfile => (m_device?.MemoryProfile ?? default);
    // Published by RefreshMemoryReading on the frame thread; any thread may read it.
    GpuMemoryReading IGpuDeviceContext.MemoryReading => ((m_device is not null)
        ? m_memoryRefresh.Reading
        : ((m_memoryRefresh.Serial == 0UL)
            ? GpuMemoryReading.Absent
            : GpuMemoryReading.Lost(serial: m_memoryRefresh.Serial)));

    GpuMemoryReadingView IGpuDeviceContext.BorrowMemoryReading() => ((m_device is not null)
        ? m_memoryRefresh.Borrow()
        : ((IGpuDeviceContext)this).MemoryReading.Borrow());

    // Vulkan's budget has no change signal, so the frame thread reads it at the backends' fixed interval; one rule across
    // devices, so a recreated device's serial keeps moving forward.
    private readonly GpuMemoryReadingRefresh m_memoryRefresh = new(serial: 0UL);
    private GpuSegmentReading[] m_budgetScratch = [];

    private VulkanLogicalDevice? m_memoryReadDevice;

    /// <inheritdoc/>
    /// <remarks>Recorded in the device's memory counts (<see cref="GpuDeviceMemoryWork.Priorities"/>), which the memory
    /// arena reads as it makes each block, so the call may precede the device's creation; a device created without
    /// <c>VK_EXT_memory_priority</c> allocates every block at the default priority.</remarks>
    void IGpuDeviceContext.PrioritizeMemory(string owner, GpuResidencyPriority priority) => memory?.Priorities.Prefer(owner: owner, priority: priority);
    // The ledger's device refusals as the last refresh read them; a count that moved makes the reading stale.
    private long m_memoryRefusals;

    /// <summary>Reads the device's budget and usage per heap under the backends' one refresh rule
    /// (<see cref="GpuMemoryReadingRefresh"/>): when a second has passed since the last read, the device changed, or
    /// the device refused an allocation since (<see cref="GpuDeviceMemoryWork.DeviceRefusals"/>),
    /// publishing a new reading whose serial moves when a budget differs from the last; otherwise makes no driver call. A
    /// renderer with no device publishes nothing and brings none up.</summary>
    public void RefreshMemoryReading() {
        var device = m_device;

        if ((device?.MemorySegments is not { } segments) || (m_instance is null)) {
            return;
        }

        var now = Stopwatch.GetTimestamp();

        var refusals = (device.Commands.Memory?.DeviceRefusals ?? 0L);

        if (!m_memoryRefresh.Due(signalled: (!ReferenceEquals(objA: device, objB: m_memoryReadDevice) || (refusals != m_memoryRefusals)), timestamp: now)) {
            return;
        }

        m_memoryRefusals = refusals;

        if (m_budgetScratch.Length != segments.Segments.Count) { m_budgetScratch = new GpuSegmentReading[segments.Segments.Count]; }
        var readings = m_budgetScratch;
        physicalDeviceApi.ReadMemoryBudget(
            readings: readings,
            budgetEnabled: device.MemoryBudgetEnabled,
            estimated: out var estimated,
            instance: m_instance.Commands,
            physicalDeviceHandle: m_physicalDevice.Handle,
            segments: segments
        );

        m_memoryReadDevice = device;
        m_memoryRefresh.Publish(estimated: estimated, readings: readings, segments: segments, timestamp: now);
    }

    /// <summary>Gets the logical device, valid after <see cref="Initialize"/>. Any thread may read it; a creation holds
    /// what it reads (<see cref="IVulkanDeviceContext.HoldDevice"/>).</summary>
    /// <exception cref="DeviceLostException">The device is down for a recreation (<see cref="RecreateDevice"/>) that has
    /// not brought one back yet.</exception>
    /// <exception cref="InvalidOperationException">The renderer has never been initialized, or has been disposed.</exception>
    public VulkanLogicalDevice Device => (Volatile.Read(location: ref m_device) ?? ThrowNoDevice());
    /// <summary>The Vulkan instance, valid after <see cref="Initialize"/>.</summary>
    public VulkanInstance Instance => (m_instance ?? throw new InvalidOperationException(message: "The renderer must be initialized before its instance is used."));
    /// <summary>The logical device as the shared device-context view (alias of <see cref="Device"/>).</summary>
    public VulkanLogicalDevice LogicalDevice => Device;

    private VulkanLogicalDevice ThrowNoDevice() =>
        (Volatile.Read(location: ref m_recovering)
            ? throw new DeviceLostException(message: "The Vulkan device is down for a recreation that has not brought one back yet.")
            : throw new InvalidOperationException(message: "The renderer must be initialized before its device is used."));
    /// <summary>The selected physical device; valid after <see cref="Initialize"/>.</summary>
    public VkPhysicalDevice PhysicalDevice => m_physicalDevice;
    /// <summary>Gets the neutral services bound to this renderer as its device context, created on the first read.
    /// Reading it never brings the device up, and a device recreated after a loss is reached through the same
    /// services.</summary>
    public GpuDeviceServices Services => (Volatile.Read(location: ref m_services) ?? CreateServices());
    /// <summary>The current render pass; valid after the first <see cref="BeginFrame"/> and replaced on
    /// resize (see <see cref="PresentationResourcesRecreated"/>).</summary>
    public VulkanRenderPass RenderPass => (m_renderPass ?? throw new InvalidOperationException(message: "Presentation resources are not available until the first BeginFrame."));

    /// <summary>The renderer's presentation counters, the <c>presentation.vulkan</c> work source: each
    /// <see cref="VulkanFramePresentationResult.Skipped"/> outcome counts one <c>presentation.skipped</c>. The
    /// composition owns the source and hands it in, so a counter readout never has to create the renderer.</summary>
    public PresentationWork Presentation { get; } = presentation;

    /// <summary>The window surface; valid after <see cref="Initialize"/>.</summary>
    public VulkanSurface Surface => (m_surface ?? throw new InvalidOperationException(message: "The renderer must be initialized before its surface is used."));
    /// <summary>The current swapchain; valid after the first <see cref="BeginFrame"/> and replaced on
    /// resize (see <see cref="PresentationResourcesRecreated"/>).</summary>
    public VulkanSwapchain Swapchain => (m_swapchain ?? throw new InvalidOperationException(message: "Presentation resources are not available until the first BeginFrame."));
    /// <summary>Gets what the current swapchain presents, its format and color space, or <see langword="null"/> while no
    /// swapchain exists.</summary>
    public DisplayOutput? Output => m_swapchain?.Output;
    /// <summary>Gets the display's cadence as the presentation engine shows the current swapchain's frames
    /// (<see cref="VulkanSwapchain.RefreshCycleNanoseconds"/>), or <see cref="Puck.Abstractions.Pacing.DisplaySignalTiming.Unknown"/>
    /// while no swapchain exists or the device cannot tell. Never waits.</summary>
    public Puck.Abstractions.Pacing.DisplaySignalTiming RefreshCycle => ((m_swapchain?.RefreshCycleNanoseconds() is { } nanoseconds and > 0UL)
        ? new Puck.Abstractions.Pacing.DisplaySignalTiming(hertz: (1e9 / nanoseconds))
        : Puck.Abstractions.Pacing.DisplaySignalTiming.Unknown);

    void IGpuDeviceContext.WaitIdle() => WaitForGpuIdle();

    // The first reader's set is kept; another created by a racing first read binds nothing native and is dropped.
    private GpuDeviceServices CreateServices() {
        var created = createServices(this);

        return (Interlocked.CompareExchange(
            comparand: null,
            location1: ref m_services,
            value: created
        ) ?? created);
    }

    // The current device's cache; a device recreated after a loss brings its own, loaded from the same file.

    // Builds the boot chain into the renderer's fields: instance, window surface, physical-device selection, and the
    // logical device (which reads the device's identity). Whatever fails, and whatever it throws, tears down every
    // link it built before rethrowing, so the renderer is left with no chain and the next attempt starts clean.
    private void CreateDeviceChain(NativeSurfaceBinding binding) {
        try {
            m_instance = instanceFactory.Create(
                applicationName: options.ApplicationName,
                displayKind: binding.DisplayKind,
                validation: options.Validation
            );
            m_surface = surfaceFactory.Create(
                binding: binding,
                instance: m_instance.Commands
            );
            m_physicalDevice = physicalDeviceSelector.Select(
                instance: m_instance,
                surface: m_surface
            );
            var device = logicalDeviceFactory.Create(
                instance: m_instance,
                physicalDevice: m_physicalDevice
            );
            device.Commands.TrackTeardown(owner: this);
            Volatile.Write(location: ref m_device, value: device);
            Volatile.Write(location: ref m_recovering, value: false);
        } catch {
            DisposeDeviceChain();

            throw;
        }
    }
    // Destroys the logical device, the surface and the instance, children first, and forgets the physical device and
    // its cached LUID: a rebuilt chain may select another adapter. The one teardown of the boot chain.
    private void DisposeDeviceChain() {
        // The device's disposal waits for the creations holding it, so m_device stays this device until none does: a
        // creation that held it reads it again unchanged.
        m_device?.Dispose();
        Volatile.Write(location: ref m_device, value: null);
        m_surface?.Dispose();
        m_surface = null;
        m_instance?.Dispose();
        m_instance = null;
        m_physicalDevice = default;
        m_adapterLuid = null;
    }
    private void DisposePresentationResources() {
        TryWaitIdle();

        for (var slot = 0; (slot < PresentFrameRingSize); slot++) {
            m_synchronizations[slot]?.Dispose();
            m_synchronizations[slot] = null;
            m_commandResources[slot]?.Dispose();
            m_commandResources[slot] = null;
        }

        m_frameSlot = 0;
        m_framebufferSet?.Dispose();
        m_framebufferSet = null;
        m_renderPass?.Dispose();
        m_renderPass = null;
        m_swapchain?.Dispose();
        m_swapchain = null;
    }
    private void EnsurePresentationResources(uint width, uint height) {
        var device = m_device!;
        var supportDetails = swapchainSupportApi.Query(
            instance: m_instance!,
            physicalDevice: m_physicalDevice,
            surface: m_surface!
        );

        if (!supportDetails.IsComplete) {
            throw new InvalidOperationException(message: "The selected Vulkan device does not support presenting to the window surface.");
        }

        // All three are preferences: the factory falls back (mailbox/immediate/FIFO; SDR in the first swapchain format
        // offered) when the surface does not support them.
        var preferredPresentMode = presentationOptions.PresentMode switch {
            PresentMode.Vsync => ((uint?)VulkanPresentMode.Fifo),
            PresentMode.Mailbox => VulkanPresentMode.Mailbox,
            PresentMode.Immediate => VulkanPresentMode.Immediate,
            PresentMode.Adaptive => VulkanPresentMode.FifoRelaxed,
            _ => null,
        };

        m_swapchain = swapchainFactory.Create(
            desiredHeight: height,
            desiredWidth: width,
            logicalDevice: device,
            preferredFormat: presentationOptions.SurfaceFormat,
            preferredPresentMode: preferredPresentMode,
            requestedColorSpace: presentationOptions.ColorSpace,
            supportDetails: supportDetails,
            surface: m_surface!
        );
        m_renderPass = renderPassFactory.Create(
            logicalDevice: device,
            swapchain: m_swapchain
        );
        m_framebufferSet = framebufferSetFactory.Create(
            logicalDevice: device,
            renderPass: m_renderPass,
            swapchain: m_swapchain
        );
        // One full set of per-image command buffers AND one synchronization object PER presentation ring slot
        // (fences start signaled, so the first WaitForFrameSlot on each slot passes free); the ring restarts at
        // slot 0 with every rebuilt chain.
        for (var slot = 0; (slot < PresentFrameRingSize); slot++) {
            m_commandResources[slot] = commandResourcesFactory.Create(
                commandBufferCount: ((uint)m_framebufferSet.FramebufferHandles.Count),
                logicalDevice: device
            );
            m_synchronizations[slot] = frameSynchronizationFactory.Create(
                logicalDevice: device,
                renderFinishedSemaphoreCount: m_commandResources[slot]!.CommandBufferHandles.Count
            );
        }

        m_frameSlot = 0;

        PresentationResourcesRecreated?.Invoke();
    }
    // A wait-for-idle that tolerates an already-lost device: the drain's fence wait returns VK_ERROR_DEVICE_LOST on a lost
    // device (surfaced as DeviceLostException), which during teardown means "nothing left to drain" — swallow it.
    private void TryWaitIdle() {
        if (m_device is null) {
            return;
        }

        try {
            m_device.WaitIdle();
        } catch (DeviceLostException) {
            // Device already lost; there is no in-flight work to wait on.
        }
    }

    /// <summary>Prepares the next frame: (re)creates presentation resources when this is the first frame, the
    /// target size changed, or the last present reported the swapchain out of date.</summary>
    /// <param name="width">The current render-target width in pixels.</param>
    /// <param name="height">The current render-target height in pixels.</param>
    public void BeginFrame(uint width, uint height) {
        if (
            (m_device is null) ||
            (width == 0) ||
            (height == 0)
        ) {
            return;
        }

        if (
            (m_swapchain is null) ||
            m_needsRecreate ||
            (width != m_width) ||
            (height != m_height)
        ) {
            m_height = height;
            m_width = width;

            DisposePresentationResources();
            EnsurePresentationResources(
                height: height,
                width: width
            );
            m_needsRecreate = false;
        }
    }
    /// <inheritdoc/>
    /// <remarks>The release follows a teardown drain (<see cref="GpuTeardown"/>): a device drained or proven lost is
    /// destroyed with its chain; one neither by the teardown's deadline is kept, with everything on it, until the process
    /// exits, since its queued work may still read it.</remarks>
    public void Dispose() {
        if (GpuTeardown.Drain(device: this) == GpuTeardownOutcome.Kept) {
            return;
        }

        DisposePresentationResources();
        DisposeDeviceChain();
    }
    /// <summary>Boots the Vulkan instance, surface, and device for a native surface binding at the given
    /// initial size. Presentation resources are created lazily on the first <see cref="BeginFrame"/>.</summary>
    /// <param name="binding">The native surface binding to present into.</param>
    /// <param name="width">The initial render-target width in pixels.</param>
    /// <param name="height">The initial render-target height in pixels.</param>
    public void Initialize(NativeSurfaceBinding binding, uint width, uint height) {
        if (!binding.HasSurfacePayload) {
            throw new InvalidOperationException(message: $"The native surface binding carries no payload for display kind '{binding.DisplayKind}'.");
        }

        m_height = height;
        m_width = width;

        // A REACTIVATION (e.g. the backend switch returning to Vulkan): the instance + device deliberately survive
        // ReleasePresentation — the renderer IS the published device-context capability and the parent of every node
        // resource — so only the window surface is recreated; the swapchain chain follows lazily on the next
        // BeginFrame. The same window backs the new surface, so the original present-support selection still holds.
        if (
            (m_instance is not null) &&
            (m_device is not null)
        ) {
            m_surface?.Dispose();
            m_surface = surfaceFactory.Create(
                binding: binding,
                instance: m_instance.Commands
            );
            m_needsRecreate = true;

            return;
        }

        CreateDeviceChain(binding: binding);
    }
    /// <summary>Records and presents one frame from caller-supplied draw commands and the pipelines they
    /// reference, over the image the present pass clears to opaque black; no draw commands present the cleared image. A
    /// no-op until the first successful <see cref="BeginFrame"/>.</summary>
    /// <param name="drawCommands">The draw commands, in order; may be empty.</param>
    /// <param name="graphicsPipelines">The pipelines the draw commands name; may be empty when they are.</param>
    /// <param name="waits">Whether the frame waits, for a bounded time, for its fence and a swapchain image rather than
    /// skipping at once: a frame that must replace what the display shows.</param>
    /// <returns><see langword="true"/> when the frame was presented.</returns>
    /// <exception cref="DeviceLostException">The present reported a lost device or surface.</exception>
    public bool Present(
        IReadOnlyList<VulkanDrawCommand> drawCommands,
        IReadOnlyDictionary<AssetContentHash, IGpuPipeline> graphicsPipelines,
        bool waits = false
    ) {
        ArgumentNullException.ThrowIfNull(drawCommands);
        ArgumentNullException.ThrowIfNull(graphicsPipelines);

        if (
            (m_device is null) ||
            (m_swapchain is null)
        ) {
            return false;
        }

        var outcome = framePresenter.Present(
            commandResources: m_commandResources[m_frameSlot]!,
            frameSynchronization: m_synchronizations[m_frameSlot]!,
            logicalDevice: m_device,
            state: (commandBufferRecorder, Resources: m_commandResources[m_frameSlot]!, drawCommands,
                Buffers: m_framebufferSet!, graphicsPipelines, Pass: m_renderPass!, Swapchain: m_swapchain),
            recordAcquiredImage: static (state, imageIndex) => state.commandBufferRecorder.RecordImage(
                commandResources: state.Resources,
                drawCommands: state.drawCommands,
                framebufferSet: state.Buffers,
                graphicsPipelines: state.graphicsPipelines,
                imageIndex: ((int)imageIndex),
                renderPass: state.Pass,
                swapchain: state.Swapchain
            ),
            swapchain: m_swapchain,
            waits: waits
        );

        if (outcome.Result == VulkanFramePresentationResult.Presented) {
            // The frame's blit submitted and armed this slot's in-flight fence — advance the presentation ring. A
            // skipped/recreate outcome leaves the slot in place (its fence state is unchanged or the whole chain is
            // about to be rebuilt), so the ring can never run ahead of what was actually submitted.
            m_frameSlot = ((m_frameSlot + 1) % PresentFrameRingSize);
        } else if (outcome.Result == VulkanFramePresentationResult.RecreatePresentationResources) {
            m_needsRecreate = true;
        } else if (outcome.Result == VulkanFramePresentationResult.ResetVulkanResources) {
            // Device/surface lost — surface it as the neutral recoverable signal for the host pump (this outcome was
            // produced but consumed nowhere before; it is now the device-loss recovery trigger).
            throw new DeviceLostException(message: ("Vulkan present reported a lost device or surface." +
                ((m_device.Commands.Fault.Report is { } report) ? $"\n{report}" : string.Empty)));
        } else if (outcome.Result == VulkanFramePresentationResult.Skipped) {
            // The fence/acquire was not ready this tick — no GPU work submitted. Counted as presentation.skipped, which
            // world.counters reads; not itself an error, so nothing else reacts to it. Under the frame ring this path
            // is LIVE whenever the swapchain is backpressured (no image acquirable at timeout 0) — the produced frame's
            // compute still ran; only its blit is dropped.
            Presentation.RecordSkip();
        }

        // A suboptimal swapchain's frame is presented before the recreate outcome reports it; counting it as not presented
        // only owes one more present.
        return (outcome.Result == VulkanFramePresentationResult.Presented);
    }
    /// <summary>Recreates the lost chain IN PLACE — keeping this renderer's object identity so the published
    /// device-context capability and every node that resolved it stay valid (they release + rebuild their own resources).
    /// Recreates the whole boot chain — INSTANCE, surface, physical-device selection, logical device — and (lazily, via
    /// <see cref="m_needsRecreate"/>) the presentation resources. The instance is deliberately rebuilt, NOT kept: a real
    /// adapter removal leaves the startup instance enumerating a device that no longer exists, and vkCreateDevice against
    /// that stale physical device native-crashes in some ICDs. A fresh instance created after the removal enumerates only
    /// the adapters actually present, so while the GPU is absent NO physical device is selectable and vkCreateDevice is
    /// never reached — the selection failure is surfaced as a neutral <see cref="DeviceLostException"/> for the host pump
    /// to wait on and retry (each retry rebuilds a fresh instance). Called on the pump thread during device-loss recovery.</summary>
    public void RecreateDevice(NativeSurfaceBinding binding, uint width, uint height) {
        m_height = height;
        m_width = width;
        // Until a chain is back, a read of the device on any thread is a loss, not a renderer used before its start.
        Volatile.Write(location: ref m_recovering, value: true);

        // Tear the lost chain down completely — presentation resources, device, surface, AND the instance — so the
        // rebuild below re-enumerates adapters from scratch (TryWaitIdle inside DisposePresentationResources swallows the
        // device-lost a drain would raise).
        DisposePresentationResources();
        DisposeDeviceChain();

        // While the adapter is still absent the fresh instance enumerates no suitable physical device, so Select fails
        // BEFORE vkCreateDevice is reached (avoiding the ICD crash). The chain has torn itself down whatever failed, so
        // the next retry starts clean; any failure is surfaced as the neutral DeviceLostException so the host pump treats
        // it as "device not back yet" and waits/retries.
        try {
            CreateDeviceChain(binding: binding);
        } catch (Exception exception) when ((exception is not DeviceLostException)) {
            throw new DeviceLostException(
                message: "The Vulkan device could not be recreated yet (the adapter is unavailable).",
                innerException: exception
            );
        }

        // The swapchain-dependent resources rebuild on the next BeginFrame, which also fires
        // PresentationResourcesRecreated so the compositor rebuilds its (now device-changed) blit resources.
        m_needsRecreate = true;
    }
    /// <summary>Releases the window-bound presentation stack — the swapchain-dependent resources plus the surface —
    /// while KEEPING the instance and logical device alive (the deactivation half of <see cref="Initialize"/>'s reuse
    /// contract). The renderer is the published device-context capability and every node resource is a child of its
    /// device, so a presenter deactivation (a backend switch away from Vulkan) must not destroy the device under
    /// them — that is a use-after-free at their eventual release. Full device teardown belongs to <see cref="Dispose"/>
    /// alone (the renderer is a container-owned singleton, disposed at host shutdown after the render root).</summary>
    public void ReleasePresentation() {
        DisposePresentationResources();
        m_surface?.Dispose();
        m_surface = null;
    }
    /// <summary>Forwards the closed-loop present-timing sample (from VK_KHR_present_wait) for the host pacer to phase-lock to.</summary>
    /// <param name="presentCount">When this returns <see langword="true"/>, the monotonic confirmed-present count.</param>
    /// <param name="presentTimestampTicks">When this returns <see langword="true"/>, the present's timestamp in <see cref="System.Diagnostics.Stopwatch"/> ticks.</param>
    /// <returns><see langword="true"/> when a usable sample exists; otherwise <see langword="false"/>.</returns>
    public bool TryGetPresentTiming(out uint presentCount, out long presentTimestampTicks) =>
        framePresenter.TryGetPresentTiming(
            presentCount: out presentCount,
            presentTimestampTicks: out presentTimestampTicks
        );
    /// <summary>Blocks until at most one present still waits for the display, when the swapchain presents FIFO and the
    /// device supports <c>VK_KHR_present_wait</c>: the wait the host paces off, which services the calling thread's
    /// registered work within <paramref name="serviceFor"/> (<see cref="Abstractions.Waiting.HostWaits.PaceOn{TSlices}"/>).</summary>
    /// <param name="serviceFor">The time within which the wait may run the calling thread's registered work.</param>
    /// <returns><see langword="true"/> when the present before the last is visible; <see langword="false"/> when no
    /// swapchain exists, it does not present FIFO, present wait is unsupported, fewer than two presents reached it,
    /// nothing was presented since the last wait, or the bounded wait did not succeed.</returns>
    public bool TryWaitForPresentQueue(TimeSpan serviceFor) =>
        ((m_device is not null) &&
        (m_swapchain is { PresentMode: VulkanPresentMode.Fifo }) &&
        framePresenter.TryWaitForPresentQueue(
            logicalDevice: m_device,
            serviceFor: serviceFor,
            swapchain: m_swapchain
        ));
    /// <summary>The frame-ring gate: blocks until the CURRENT presentation slot's in-flight fence signals — the fence
    /// armed by the present <see cref="PresentFrameRingSize"/> frames ago, whose blit was queued AFTER that whole
    /// frame's compute submits, so its signal proves that frame's GPU work fully retired. This is the pipelined
    /// replacement for the per-frame <see cref="WaitForGpuIdle"/> drain (which remains the recovery/teardown path):
    /// with a ring of 2 the host produces frame N while the GPU still executes frame N−1. A no-op before the first
    /// frame (fences are created signaled) or when presentation resources are not built.</summary>
    public void WaitForFrameSlot() {
        if (
            (m_device is null) ||
            (m_synchronizations[m_frameSlot] is not { } synchronization)
        ) {
            return;
        }

        // Unbounded like a device drain; a device loss surfaces as the neutral DeviceLostException for recovery.
        synchronization.WaitForInFlightFence().ThrowIfFailed(device: synchronization.Device, operation: "vkWaitForFences");
    }
    public void WaitForGpuIdle() {
        if (m_device is null) {
            return;
        }

        m_device.WaitIdle();
    }
}
