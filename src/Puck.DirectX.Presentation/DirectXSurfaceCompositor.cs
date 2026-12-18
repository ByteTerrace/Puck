using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Waiting;
using Puck.Abstractions.Windowing;
using Puck.DirectX.Apis;
using Puck.DirectX.Interop;
using Puck.Hosting;
using Puck.Shaders;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Security;
using Windows.Win32.System.Com;
using static Puck.DirectX.DirectXConstants;

namespace Puck.DirectX.Presentation;

/// <summary>
/// Owns the DXGI flip-model swap chain, back-buffer RTVs, one descriptor pool of the device's shader-visible heaps
/// (<see cref="DirectXShaderVisibleHeaps"/>) holding the display encode's set, its source image, its sampler and its
/// block, and a lease on the encode pipeline, the <see cref="GpuPassPipelineCache"/> entry of <see cref="SurfaceEncoder"/>
/// in the swap chain's format. It creates no shader-visible heap of its own: the pool is admitted through
/// <see cref="IGpuBindings.CanAdmit"/> like every other owner's, and a CPU surface is uploaded through the device's
/// <see cref="IGpuSurfaceUpload"/>. On every frame it:
/// <list type="bullet">
///   <item>resets the per-frame command allocator and command list,</item>
///   <item>delegates recording to the injected <see cref="IDirectXCommandListRecorder"/>,</item>
///   <item>closes, executes, and presents the command list.</item>
/// </list>
/// <para>
/// The encode path (<see cref="Blit"/>) builds a single <see cref="DirectXDrawCommand"/> that encodes one
/// <see cref="Surface"/> fullscreen in the swap chain's <see cref="DisplayOutput"/> at the host's paper-white level. The multi-draw path (<see cref="Present"/>) accepts a caller-supplied
/// list of draw commands so the compositor can be driven for arbitrary compositing scenarios without changing
/// this class.
/// </para>
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXSurfaceCompositor : IDisposable {
    // One back buffer more than the frame latency: a composed (DWM) window's on-screen buffer stays with the compositor
    // until the next frame is composed, so at two buffers the frame queued behind it has nothing to draw into and misses
    // the following refresh.
    private const uint FrameCount = (MaximumFrameLatency + 1);
    // Variable-refresh-rate tearing: the swap chain must be created (and resized) with the ALLOW_TEARING flag and
    // presented with the matching Present flag. Both are UINT bitmasks in the DXGI headers.
    private const uint DxgiSwapChainFlagAllowTearing = 0x00000800; // DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING
    private const uint DxgiPresentAllowTearing = 0x00000200;       // DXGI_PRESENT_ALLOW_TEARING
    // Every swap chain is a FRAME_LATENCY_WAITABLE_OBJECT swap chain at a maximum frame latency of two: the waitable is
    // signaled once at most one presented frame is still queued, which on a sync-interval present is the vertical blank
    // that shows the frame before it. One queued frame lets a frame's CPU work overlap the previous frame's GPU work, so
    // a frame needs each stage, not their sum, to fit a refresh. A Vsync host paces off the waitable (TryWaitForFrame); in
    // every other mode BeginFrame waits on it, which bounds the queue, and the tearing modes timestamp it
    // (GetFrameStatistics has no vblank sync point at sync interval 0).
    private const uint DxgiSwapChainFlagFrameLatencyWaitableObject = 0x00000040; // DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT
    private const uint MaximumFrameLatency = 2;
    // The wait budget of one wait on the frame-latency waitable, so a stalled or occluded present pipeline can never hang
    // the pump: a hundred milliseconds, six refreshes at 60 Hz. A default awaiting measurement on a minimized and an
    // occluded window: the shortest bound a presenting display never reaches.
    private static readonly TimeSpan FrameLatencyWaitBudget = TimeSpan.FromMilliseconds(value: 100);
    private static readonly WaitReason FrameAcceptedReason = new(Subsystem: "directx", WaitsFor: "the swap chain to accept a frame");
    // The name the encode's pool and block are admitted and named under.
    private const string EncodeOwner = "display-encode";

    // The SDR outputs a flip-model swap chain presents on any display: 8-bit unsigned normalized, in either channel order.
    private static readonly DisplayOutput[] SdrOutputs = [
        DisplayOutput.Sdr(format: GpuPixelFormat.B8G8R8A8Unorm),
        DisplayOutput.Sdr(format: GpuPixelFormat.R8G8B8A8Unorm),
    ];

    private readonly IDirectXCommandListRecorder m_commandListRecorder;
    private readonly GpuPassPipelineCache m_pipelines;
    private readonly PresentationWork m_presentation;
    private readonly double m_paperWhiteNits;
    private readonly GpuPixelFormat m_preferredFormat;
    private readonly DisplayColorSpace m_requestedColorSpace;
    private readonly PresentMode m_presentMode;
    // Vsync presents at the refreshes the host's pacing selects (1 to ISwapChainPacing.MaxRefreshesPerPresent), every
    // other mode at sync interval 0.
    private uint m_syncInterval;

    private readonly nint[] m_backBuffers = new nint[FrameCount];
    // One command allocator/list per swap-chain buffer (indexed by IDXGISwapChain3::GetCurrentBackBufferIndex,
    // queried identically in BeginFrame and Present with no intervening Present call between the two reads, so
    // both reads return the same index) — the standard D3D12 multi-frame-in-flight pattern. Each slot's
    // allocator may only be Reset() once the GPU has finished the commands last recorded into it; m_frameFenceValues
    // tracks that per slot so BeginFrame can wait on exactly the slot about to be reused instead of draining the
    // whole device every frame.
    private readonly nint[] m_commandAllocators = new nint[FrameCount];
    private readonly nint[] m_commandLists = new nint[FrameCount];
    private readonly ulong[] m_frameFenceValues = new ulong[FrameCount];

    // The encode pipeline's lease on the device's pass pipelines, held from Initialize to Dispose.
    private GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? m_encodeLease;
    private IGpuBindings? m_bindings;
    // The encode block for the chosen output, written once the output is chosen.
    private IGpuStorageBuffer? m_encodeBlock;
    // Each ring slot's encode draw command, set and last written source view: Blit rewrites only the slot's own set,
    // whose last reader is the slot's previous present, which BeginFrame waited out, so changing the shown image never
    // waits for the other slots' frames.
    private readonly DirectXDrawCommand[]?[] m_encodeDrawCommands = new DirectXDrawCommand[]?[FrameCount];
    private readonly nint[] m_encodeSets = new nint[FrameCount];
    private readonly nint[] m_lastEncodedViews = new nint[FrameCount];
    // The encode group's pool, a range of the device's heaps holding every slot's set.
    private nint m_encodePool;
    private IGpuSurfaceUpload? m_cpuUpload;
    private nint m_frameFence;
    private HANDLE m_frameFenceEvent;
    private DirectXDeviceCommandCalls m_commandCalls;

    private ulong m_nextFrameFenceValue = 1;

    private IGpuSurfaceImport? m_surfaceImport;
    private uint m_height;
    // Set when the swap chain is created: the ALLOW_TEARING swap-chain flag (carried into ResizeBuffers too) and the
    // matching Present flag, both non-zero only for Immediate mode on a display that supports tearing.
    private uint m_presentFlags;
    // What the swap chain presents, chosen when it is created (SelectOutput), and its back buffers' two formats.
    private DisplayOutput m_output;
    private GpuPixelFormat m_surfaceFormat;
    private DXGI_FORMAT m_swapChainFormat;
    private nint m_rtvHeap;
    private uint m_rtvStride;
    private uint m_swapChainFlags;
    private nint m_swapChain;
    private uint m_width;
    // Closed-loop present timing. Vsync/Mailbox read GetFrameStatistics after each present (a TRUE display-scanout
    // timestamp). Immediate/Adaptive instead timestamp the frame-latency waitable's signal (a present-pipeline signal —
    // the prior present being retired — timestamped with Stopwatch, the same QPC clock as SyncQPCTime). Either way the
    // pacer consumes only the inter-sample delta, so the two timestamp meanings phase-lock identically.
    // m_presentTimingAvailable = false signals "no sample" (disjoint stats, or a waitable timeout) → open-loop fallback.
    // All on the single pump thread that presents.
    private uint m_lastPresentCount;
    private long m_lastPresentQpcTicks;
    private bool m_presentTimingAvailable;
    // The swap chain's frame-latency waitable HANDLE; null before creation.
    private HANDLE m_frameLatencyWaitable;
    // The waitable as a managed handle, which the host's serviced wait sleeps on beside its wake (HostWaits.PaceOn); null
    // while no waitable exists.
    private BorrowedWaitHandle? m_frameLatencyWaitHandle;
    // Whether a wait on the waitable has returned since the last present: the waitable is a semaphore counting the frames
    // the queue accepts, so each present takes exactly one wait, whichever of TryWaitForFrame and BeginFrame makes it.
    private bool m_frameAccepted;

    /// <summary>Initializes a new instance of the <see cref="DirectXSurfaceCompositor"/> class.</summary>
    /// <param name="commandListRecorder">Records draw commands into the per-frame command list.</param>
    /// <param name="presentationOptions">The neutral present-mode, surface-format, color-space and paper-white
    /// preferences.</param>
    /// <param name="pipelines">The composition's pass pipelines, which the display encode is an entry of.</param>
    /// <param name="presentation">The presentation counters a present with no swap chain records its skip in.</param>
    /// <exception cref="ArgumentNullException"><paramref name="commandListRecorder"/>, <paramref name="presentationOptions"/>, <paramref name="pipelines"/> or <paramref name="presentation"/> is <see langword="null"/>.</exception>
    public DirectXSurfaceCompositor(
        IDirectXCommandListRecorder commandListRecorder,
        PresentationOptions presentationOptions,
        GpuPassPipelineCache pipelines,
        PresentationWork presentation
    ) {
        ArgumentNullException.ThrowIfNull(commandListRecorder);
        ArgumentNullException.ThrowIfNull(presentationOptions);
        ArgumentNullException.ThrowIfNull(pipelines);
        ArgumentNullException.ThrowIfNull(presentation);

        m_commandListRecorder = commandListRecorder;
        m_presentation = presentation;
        m_pipelines = pipelines;
        m_paperWhiteNits = presentationOptions.PaperWhiteNits;
        m_presentMode = presentationOptions.PresentMode;
        m_preferredFormat = presentationOptions.SurfaceFormat;
        m_requestedColorSpace = presentationOptions.ColorSpace;
        m_syncInterval = ((PresentMode.Vsync == m_presentMode)
            ? 1u
            : 0u
        );
    }

    /// <summary>Selects the display refreshes each following Vsync present waits for, then blocks until the swap chain's
    /// frame-latency waitable accepts another frame: until at most one presented frame is still queued, or
    /// 100 milliseconds have passed. The wait services the calling thread's registered work meanwhile, within
    /// <paramref name="serviceFor"/> (<see cref="HostWaits.PaceOn"/>), as the host's
    /// timer wait does.</summary>
    /// <param name="refreshesPerPresent">The refreshes each present waits for, at most
    /// <see cref="ISwapChainPacing.MaxRefreshesPerPresent"/>; zero asks for no pacing.</param>
    /// <param name="serviceFor">The time within which the wait may run the calling thread's registered work.</param>
    /// <returns><see langword="true"/> when the waitable paced this iteration; <see langword="false"/> when no pacing was
    /// asked for, no swap chain exists, the present mode is not <see cref="PresentMode.Vsync"/>, a wait already returned
    /// since the last present, or the bound passed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="refreshesPerPresent"/> is above
    /// <see cref="ISwapChainPacing.MaxRefreshesPerPresent"/>.</exception>
    public bool TryWaitForFrame(uint refreshesPerPresent, TimeSpan serviceFor) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            other: ISwapChainPacing.MaxRefreshesPerPresent,
            value: refreshesPerPresent
        );

        if (PresentMode.Vsync != m_presentMode) {
            return false;
        }

        m_syncInterval = Math.Max(
            val1: 1u,
            val2: refreshesPerPresent
        );

        if (
            (0u == refreshesPerPresent) ||
            (0 == m_swapChain) ||
            m_frameAccepted
        ) {
            return false;
        }

        return WaitForFrameAccepted(serviceFor: serviceFor);
    }

    /// <summary>Gets what the swap chain presents, its format and color space, or <see langword="null"/> while no swap
    /// chain exists.</summary>
    public DisplayOutput? Output => ((0 == m_swapChain)
        ? null
        : m_output
    );

    /// <summary>
    /// Creates the DXGI swap chain, encode pipeline, and all supporting D3D12 objects against the shared device.
    /// Call exactly once when the host has a window handle.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="deviceContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The binding is not a Win32 surface binding.</exception>
    /// <exception cref="DirectXException">A DXGI or Direct3D 12 call failed.</exception>
    public void Initialize(DirectXDeviceContext deviceContext, NativeSurfaceBinding binding, uint width, uint height) {
        ArgumentNullException.ThrowIfNull(deviceContext);

        if (
            (NativeDisplayKind.Win32 != binding.DisplayKind) ||
            (binding.Win32 is null)
        ) {
            throw new ArgumentException(message: "DirectX presentation requires a Win32 surface binding.");
        }

        m_width = width;
        m_height = height;
        SetOutput(output: Select(
            reported: SdrOutputs,
            requested: DisplayColorSpace.Srgb
        ));

        var device = ((ID3D12Device*)deviceContext.Device.Handle);

        CreateSwapChain(
            commandQueue: deviceContext.CommandQueueHandle,
            windowHandle: binding.Win32.Value.WindowHandle,
            height: height,
            width: width
        );
        SelectOutput();
        CreateRtvHeap(device: device);
        AcquireBackBuffers(device: device);
        AcquireEncodePipeline(deviceContext: deviceContext);
        CreateCommandInfrastructure(device: device);
    }
    // Builds the encode's sets and each slot's draw command once its pipeline has built: its acquisition waits for it
    // (AcquireEncodePipeline), and until it lands there is nothing to encode with.
    private bool EnsureEncode(DirectXDeviceContext deviceContext) {
        if (m_encodeDrawCommands[0] is not null) {
            return true;
        }
        if (m_encodeLease?.Poll() is not { } encodePipeline) {
            return false;
        }

        var encodeSets = AllocateEncodeSets(
            deviceContext: deviceContext,
            encodePipeline: encodePipeline
        );
        var heaps = deviceContext.DescriptorHeaps;

        // Each slot's encode draw command is invariant for the compositor's whole activation lifetime: every field it
        // reads is set once, above, and never reassigned. Building them once here (parity with the Vulkan compositor's
        // cached per-set draw-command arrays) removes a per-present heap allocation from Blit.
        for (var slot = 0; (slot < FrameCount); slot++) {
            m_encodeDrawCommands[slot] = [
                new DirectXDrawCommand(
                    DrawParameters: new DirectXDrawParameters(
                        instanceCount: 1,
                        vertexCount: FullscreenTriangle.VertexCount
                    ),
                    Group: DisplayEncodeLayout.Group,
                    PipelineLayoutHandle: encodePipeline.LayoutHandle,
                    SamplerHeapHandle: heaps.SamplerHeap,
                    SamplerTableGpuHandle: encodeSets[slot].SamplerGpuBase,
                    ViewHeapHandle: heaps.ViewHeap,
                    ViewTableGpuHandle: encodeSets[slot].GpuBase
                ),
            ];
        }

        return true;
    }
    /// <summary>
    /// Waits only for the ring slot this frame's <see cref="Present"/> is about to reuse (the pipelined replacement
    /// for a full-device drain — see <see cref="WaitForFrameSlot"/>), then resizes the swap chain if the window
    /// dimensions changed.
    /// </summary>
    public void BeginFrame(DirectXDeviceContext deviceContext, uint width, uint height) {
        if (m_swapChain == 0) {
            return;
        }

        // A host that paced off the swap chain already waited on the waitable after its last present; otherwise wait here,
        // at the top of the frame, for the queue to accept the frame.
        if (!m_frameAccepted) {
            _ = WaitForFrameAccepted();
        }

        WaitForFrameSlot();

        // The full-drain WaitIdle this replaced also flushed the D3D12 debug-layer message queue every frame
        // (opt-in via GpuDeviceOptions.Validation); the per-slot wait above has nothing to do with that queue, so the drain
        // is called directly to keep the same per-frame cadence.
        deviceContext.DrainDebugMessages();

        if (
            (width == m_width) &&
            (height == m_height)
        ) {
            return;
        }

        // Resizing tears down and recreates every back buffer, so every ring slot must be idle first — the
        // per-slot wait above only proves the ONE slot this frame would reuse is free.
        deviceContext.WaitIdle();

        ReleaseBackBuffers();

        ((IDXGISwapChain3*)m_swapChain)->ResizeBuffers(
            BufferCount: FrameCount,
            Height: height,
            NewFormat: m_swapChainFormat,
            SwapChainFlags: m_swapChainFlags,
            Width: width
        );

        m_width = width;
        m_height = height;

        AcquireBackBuffers(device: ((ID3D12Device*)deviceContext.Device.Handle));
    }
    /// <summary>
    /// Encodes <paramref name="surface"/> fullscreen onto the current back buffer and presents. Handles
    /// GPU-resident surfaces (via a <see cref="DirectXImageViews"/> handle), imported shared textures, and CPU pixel
    /// surfaces (uploaded through the device's <see cref="IGpuSurfaceUpload"/>). A no-op when the surface is empty, and a
    /// skipped present, the window keeping the image it shows, while the display encode's pipeline is still building;
    /// either presents a cleared back buffer instead when the surface replaces what is shown
    /// (<see cref="Surface.ReplacesShown"/>), which needs no pipeline.
    /// </summary>
    /// <param name="deviceContext">The shared device context.</param>
    /// <param name="surface">The surface to present.</param>
    /// <returns><see langword="true"/> when a frame was presented: the surface or a cleared back buffer.</returns>
    public bool Blit(DirectXDeviceContext deviceContext, Surface surface) {
        if (surface.IsEmpty) {
            return (surface.ReplacesShown && PresentCleared(deviceContext: deviceContext));
        }
        if (!EnsureEncode(deviceContext: deviceContext)) {
            if (surface.ReplacesShown) {
                return PresentCleared(deviceContext: deviceContext);
            }

            // Counted as presentation.skipped, which world.counters reads.
            m_presentation.RecordSkip();

            return false;
        }

        nint sourceView;

        if (surface.IsSameDeviceImage) {
            sourceView = surface.ImageViewHandle;
        } else if (surface.IsCpuPixels) {
            // The upload's texture is shared by every ring slot, and an in-flight frame may still sample it: its copy is
            // ordered after those frames on the queue by its own barrier, and a replaced texture retires behind the copy
            // into its replacement (GpuSurfaceUpload), so no frame wait is needed here.
            m_cpuUpload ??= deviceContext.Services.SurfaceTransferFactory.CreateUpload();
            sourceView = m_cpuUpload.Upload(
                format: surface.Format,
                height: surface.Height,
                pixels: surface.Pixels,
                width: surface.Width
            );
        } else if (surface.IsSharedHandle) {
            m_surfaceImport ??= deviceContext.Services.SurfaceTransferFactory.CreateImport();
            sourceView = m_surfaceImport.Import(
                sharedHandle: surface.SharedHandle,
                format: surface.Format,
                width: surface.Width,
                height: surface.Height
            ).ImageViewHandle;
        } else {
            throw new InvalidOperationException(message: "The surface has an unsupported payload kind.");
        }

        _ = (DirectXImageViews.Resolve(handle: sourceView) ?? throw new ObjectDisposedException(objectName: nameof(DirectXImageView), message: $"The surface names image view 0x{sourceView:X}, which has been destroyed."));

        // The slot this present records into: its set's last reader is the slot's previous present, which BeginFrame
        // waited out, so rewriting it never redirects a frame still in flight.
        var slot = ((m_swapChain == 0)
            ? 0
            : ((int)((IDXGISwapChain3*)m_swapChain)->GetCurrentBackBufferIndex()));

        // A resource's COM address can be reissued after destruction. The generational view handle identifies the
        // allocation whose descriptor was written, even when its replacement has the same resource address.
        if (sourceView != m_lastEncodedViews[slot]) {
            m_bindings!.WriteSampledImage(
                arrayElement: 0U,
                binding: DisplayEncodeLayout.SourceImageBinding,
                descriptorSetHandle: m_encodeSets[slot],
                imageViewHandle: sourceView
            );

            m_lastEncodedViews[slot] = sourceView;
        }

        return Present(
            deviceContext: deviceContext,
            drawCommands: m_encodeDrawCommands[slot]!
        );
    }
    // Presents the back buffer cleared and nothing drawn on it, which needs no pipeline; counted as presentation.cleared.
    private bool PresentCleared(DirectXDeviceContext deviceContext) {
        if (!Present(deviceContext: deviceContext, drawCommands: [])) {
            return false;
        }

        m_presentation.RecordCleared();

        return true;
    }
    /// <summary>
    /// Clears the current back buffer, submits a caller-supplied list of draw commands to it and presents. Each command
    /// specifies its own pipeline, group, descriptor heaps and descriptor tables; zero values mean "no change". Commands are replayed in list order (use <see cref="DirectXDrawCommand.SequenceKey"/>
    /// to pre-sort for painter's order); an empty list presents the cleared back buffer.
    /// </summary>
    /// <param name="deviceContext">The shared device context.</param>
    /// <param name="drawCommands">The ordered list of draw commands to execute this frame.</param>
    /// <returns><see langword="true"/> when the frame was presented; <see langword="false"/> when no swap chain exists.</returns>
    public bool Present(DirectXDeviceContext deviceContext, IReadOnlyList<DirectXDrawCommand> drawCommands) {
        if (m_swapChain == 0) {
            // No swap chain this tick: no GPU work submitted. Counted as presentation.skipped, which world.counters reads.
            m_presentation.RecordSkip();

            return false;
        }

        var swapChain = ((IDXGISwapChain3*)m_swapChain);
        var frameIndex = swapChain->GetCurrentBackBufferIndex();
        var backBuffer = ((ID3D12Resource*)m_backBuffers[frameIndex]);
        var rtvBase = GetCpuHeapStart(heap: ((ID3D12DescriptorHeap*)m_rtvHeap));
        var rtvCpuHandle = ((nint)(rtvBase.ptr + ((nuint)(frameIndex * m_rtvStride))));

        var commandListHandle = m_commandLists[frameIndex];
        var allocator = ((ID3D12CommandAllocator*)m_commandAllocators[frameIndex]);
        var commandList = ((ID3D12GraphicsCommandList*)commandListHandle);

        var calls = DirectXDeviceCommandCalls.Of(deviceContext: deviceContext);

        DirectXCommandCalls.Reset(
            allocator: allocator,
            calls: calls,
            commandList: commandList
        );

        // The present path's display encode as a GPU-capture debug group (PIX event) — the Direct3D 12 peer of the
        // Vulkan "display-encode" debug-utils label.
        DirectXDebugLabel.Begin(
            commandList: commandList,
            label: "display-encode"
        );
        m_commandListRecorder.RecordBackBuffer(
            backBufferHandle: ((nint)backBuffer),
            commandListHandle: commandListHandle,
            drawCommands: drawCommands,
            rtvCpuHandle: rtvCpuHandle,
            viewportHeight: m_height,
            viewportWidth: m_width
        );
        DirectXDebugLabel.End(commandList: commandList);

        DirectXCommandCalls.Close(
            calls: calls,
            commandList: commandList
        );

        using var attribution = GpuQueueWork.Attribute(category: GpuQueueCategory.Present);
        var executable = ((ID3D12CommandList*)commandListHandle);
        var commandQueue = ((ID3D12CommandQueue*)deviceContext.CommandQueueHandle);

        GpuQueueWork.Process.Execute(cause: GpuQueueCause.Unbatched, lists: 1);
        commandQueue->ExecuteCommandLists(
            NumCommandLists: 1,
            ppCommandLists: &executable
        );
        GpuQueueWork.Process.Present();
        var presented = swapChain->Present(
            Flags: ((DXGI_PRESENT)m_presentFlags),
            SyncInterval: m_syncInterval
        );

        // The list is on the queue whatever Present answered, so the slot's fence is signalled behind it either way: the
        // next WaitForFrameSlot on this slot then proves the GPU is done with the allocator and list just executed, and
        // a slot is never reset under work no fence covers. A refused signal pends no value (SignalNext), and the queue
        // is drained instead, so the slot's older value still proves its list retired.
        m_frameFenceValues[frameIndex] = DirectXCommandCalls.SignalNextOrDrain(
            calls: calls,
            drainQueue: static context => context.WaitIdle(),
            fence: ((ID3D12Fence*)m_frameFence),
            next: ref m_nextFrameFenceValue,
            queue: commandQueue,
            state: deviceContext
        );

        presented.ThrowIfFailed(operation: "IDXGISwapChain3::Present");
        m_frameAccepted = false;
        CapturePresentTiming(swapChain: swapChain);

        return true;
    }

    /// <summary>Blocks until the ring slot <see cref="Present"/> is about to reuse this frame — the slot's
    /// allocator/list from <see cref="FrameCount"/> presents ago — has fully retired on the GPU. This is the
    /// pipelined replacement for a full <see cref="DirectXDeviceContext.WaitIdle"/> drain every frame: the host
    /// can record frame N while the GPU still executes frame N-1 (mirroring the Vulkan compositor's
    /// <c>WaitForFrameSlot</c>). A no-op for a slot that has never been presented into (its allocator was never
    /// recorded against, so it needs no wait before its first use).</summary>
    private void WaitForFrameSlot() {
        var swapChain = ((IDXGISwapChain3*)m_swapChain);
        var frameIndex = swapChain->GetCurrentBackBufferIndex();
        var targetValue = m_frameFenceValues[frameIndex];

        if (0 == targetValue) {
            return;
        }

        DirectXCommandCalls.Wait(
            calls: m_commandCalls,
            fence: ((ID3D12Fence*)m_frameFence),
            fenceEvent: m_frameFenceEvent,
            value: targetValue
        );
    }
    /// <summary>Blocks until every presented frame has fully retired on the GPU — the guard for the resources the
    /// ring does not duplicate per slot: the single CPU-upload texture, the single encode SRV descriptor, and the
    /// per-slot allocators/lists at teardown. Any write to a cross-slot resource must run behind this, because
    /// <see cref="WaitForFrameSlot"/> only proves one slot idle while the others may still be sampling.</summary>
    private void WaitForAllFrames() {
        var lastSignaled = (m_nextFrameFenceValue - 1);

        if (
            (m_frameFence == 0) ||
            (lastSignaled == 0)
        ) {
            return;
        }

        DirectXCommandCalls.Wait(
            calls: m_commandCalls,
            fence: ((ID3D12Fence*)m_frameFence),
            fenceEvent: m_frameFenceEvent,
            value: lastSignaled
        );
    }

    /// <summary>Gets the last display-confirmed present count and its QPC timestamp (Stopwatch ticks); <see langword="false"/> when unavailable.</summary>
    /// <param name="presentCount">The most recent confirmed present count.</param>
    /// <param name="presentQpcTicks">The QPC timestamp the present was shown at.</param>
    /// <returns><see langword="true"/> when a usable sample is available.</returns>
    internal bool TryGetPresentTiming(out uint presentCount, out long presentQpcTicks) {
        presentCount = m_lastPresentCount;
        presentQpcTicks = m_lastPresentQpcTicks;

        return m_presentTimingAvailable;
    }

    // Reads the display's frame statistics after a present so the host pacer can phase-lock to the real present rhythm.
    // GetFrameStatistics returns DXGI_ERROR_FRAME_STATISTICS_DISJOINT right after creation/resize/mode-change (normal),
    // so ALL failure is caught and treated as "no timing this frame" — present timing is render-side only and must never
    // throw out of the present path.
    private void CapturePresentTiming(IDXGISwapChain3* swapChain) {
        // Tearing modes capture timing from the frame-latency waitable instead — GetFrameStatistics has no vblank
        // sync-point at sync interval 0 and would just report a stale/zero SyncQPCTime.
        if (TimesFromWaitable) {
            return;
        }

        try {
            swapChain->GetFrameStatistics(pStats: out var statistics);

            // GetFrameStatistics reflects only frames the display actually scanned out, so two presents faster than the
            // refresh return an UNCHANGED PresentCount (and the same SyncQPCTime). Availability must therefore require the
            // count to ADVANCE — otherwise the seam would report a stale sample as "available", which a consumer that does
            // not change-detect (the pacer does) could mis-read as a fresh present. SyncQPCTime > 0 still gates out the
            // DISJOINT/no-vsync case (e.g. tearing presents at sync interval 0).
            var advanced = (statistics.PresentCount != m_lastPresentCount);

            swapChain->GetLastPresentCount(pLastPresentCount: out var issued);
            // What the display showed since the last confirmed present: each confirmed present takes its sync interval of
            // refreshes, and a refresh past that showed no new frame. A frame beyond the one shown already presented then
            // (two or more issued and not yet shown at the last read: the one just presented and one ahead of it) puts
            // the repeat on the GPU or the compositor, not on the host.
            if (advanced && m_displayKnown && (statistics.SyncQPCTime > 0L)) {
                var presents = ((long)unchecked(statistics.PresentCount - m_lastPresentCount));
                var refreshes = ((long)unchecked(statistics.PresentRefreshCount - m_lastPresentRefreshCount));

                // A swap chain recreated since the last read numbers its presents afresh, which reads as a wrap.
                if ((presents < 1024L) && (refreshes < (1L << 20))) {
                    m_presentation.RecordDisplayed(presents: presents, queued: m_frameQueuedAhead, repeated: (refreshes - (presents * Math.Max(val1: 1u, val2: m_syncInterval))));
                }
            }
            m_displayKnown = (statistics.SyncQPCTime > 0L);
            m_frameQueuedAhead = (unchecked(issued - statistics.PresentCount) >= 2u);
            m_lastPresentRefreshCount = statistics.PresentRefreshCount;
            m_lastPresentCount = statistics.PresentCount;
            m_lastPresentQpcTicks = statistics.SyncQPCTime;
            m_presentTimingAvailable = (advanced && (statistics.SyncQPCTime > 0L));
        } catch {
            m_presentTimingAvailable = false;
            m_displayKnown = false;
        }
    }
    // The refresh the last confirmed present was shown on, whether the statistics it came from were usable, and whether a
    // frame beyond the one shown was already presented then (CapturePresentTiming).
    private uint m_lastPresentRefreshCount;
    private bool m_displayKnown;
    private bool m_frameQueuedAhead;
    // The tearing modes timestamp the waitable's signal: GetFrameStatistics has no vblank sync point at sync interval 0.
    private bool TimesFromWaitable => (PresentMode.Immediate == m_presentMode) || (PresentMode.Adaptive == m_presentMode);

    // Waits (bounded) on the frame-latency waitable for the queue to accept a frame, and reports whether it was
    // signaled. The tearing modes publish the wait-return instant as the present-confirmation sample: a CPU-side proxy
    // (a pipeline signal, not a display scanout time), like Vulkan's vkWaitForPresentKHR return, and the pacer uses only
    // the inter-sample delta, so the constant offset cancels. A timeout (stalled/occluded pipeline) reports no sample.
    // A waitable swap chain starts signaled (its initial latency credit), so the first wait returns before any present;
    // consumers read m_lastPresentCount as a delta, so that one sample is harmless.
    // With `serviceFor` above zero, the wait is the host's pacer wait between a present and the next iteration
    // (TryWaitForFrame): it services the pump thread's registered work while it sleeps, until `serviceFor` from now
    // (HostWaits.PaceOn), so background GPU work that completes or is offered while the display holds the next frame back
    // is taken up then, not at the next frame's pump, and none of it runs past the refresh the host expects the frame on.
    // A wait inside an iteration (BeginFrame) services nothing, and is a slice deadline wait through the door: on the pump
    // thread the iteration's allowance clips it, so a display that stops accepting frames (an occluded or minimized
    // window) holds the pump for no more than what the allowance has left, and the control phase is read again within one
    // wait budget.
    private bool WaitForFrameAccepted(TimeSpan serviceFor = default) {
        if (m_frameLatencyWaitHandle is not { } handle) {
            return false;
        }

        if (serviceFor > TimeSpan.Zero) {
            var now = Stopwatch.GetTimestamp();

            m_frameAccepted = HostWaits.PaceOn(
                deadlineTimestamp: (now + WaitDeadline.TicksOf(budget: FrameLatencyWaitBudget)),
                handle: handle,
                serviceDeadlineTimestamp: (now + ((long)(serviceFor.TotalSeconds * Stopwatch.Frequency))),
                time: TimeProvider.System
            );
        } else {
            m_frameAccepted = (HostWaits.Wait(
                deadline: WaitDeadline.In(budget: FrameLatencyWaitBudget),
                handle: handle,
                reason: in FrameAcceptedReason
            ) == WaitOutcome.Completed);
        }

        if (TimesFromWaitable) {
            if (m_frameAccepted) {
                m_lastPresentQpcTicks = Stopwatch.GetTimestamp();

                unchecked {
                    ++m_lastPresentCount;
                }
            }

            m_presentTimingAvailable = m_frameAccepted;
        }

        return m_frameAccepted;
    }

    /// <inheritdoc/>
    public void Dispose() {
        // The last present may still be executing against this slot's allocator/list — retire everything before
        // any release below. A removed or hung device has nothing left to wait on, and the releases below go on.
        try {
            WaitForAllFrames();
        } catch (DeviceLostException) {
        }

        m_cpuUpload?.Dispose();
        m_cpuUpload = null;
        m_surfaceImport?.Dispose();
        m_surfaceImport = null;
        Array.Clear(array: m_encodeDrawCommands);
        ReleaseBackBuffers();

        for (var i = 0; (i < m_commandLists.Length); i++) {
            Release(pointer: ref m_commandLists[i]);
            Release(pointer: ref m_commandAllocators[i]);
        }

        Release(pointer: ref m_frameFence);

        if (!m_frameFenceEvent.IsNull) {
            _ = PInvoke.CloseHandle(hObject: m_frameFenceEvent);
            m_frameFenceEvent = HANDLE.Null;
        }

        // The device's pass pipelines dispose the encode once no other lease holds it.
        m_encodeLease?.Release();
        m_encodeLease = null;
        // The pool's range returns to the device's heaps, and its set with it.
        m_bindings?.DestroyPool(poolHandle: m_encodePool);
        m_encodePool = 0;
        Array.Clear(array: m_encodeSets);
        Array.Clear(array: m_lastEncodedViews);
        m_bindings = null;
        m_encodeBlock?.Dispose();
        m_encodeBlock = null;
        Release(pointer: ref m_rtvHeap);
        Release(pointer: ref m_swapChain);

        // The frame-latency waitable is owned by the caller (per GetFrameLatencyWaitableObject), so close it after the
        // swap chain that produced it is released.
        CloseFrameLatencyWaitable();
    }
    // Closes the frame-latency waitable and lets go of the managed handle the host's serviced wait sleeps on, which never
    // closes it; the pump thread that waits on both is the one that closes them, so no wait is under way.
    private void CloseFrameLatencyWaitable() {
        m_frameLatencyWaitHandle?.Dispose();
        m_frameLatencyWaitHandle = null;
        if (!m_frameLatencyWaitable.IsNull) {
            _ = PInvoke.CloseHandle(hObject: m_frameLatencyWaitable);
            m_frameLatencyWaitable = default;
        }
    }

    // Whether this adapter/display supports variable-refresh tearing (needed before requesting an ALLOW_TEARING
    // swap chain for Immediate present). False when the factory predates IDXGIFactory5 or the feature is off.
    private static bool SupportsTearing(IDXGIFactory4* factory) {
        IDXGIFactory5* factory5 = null;
        var iid = IDXGIFactory5.IID_Guid;

        if (((IUnknown*)factory)->QueryInterface(
            ppvObject: ((void**)&factory5),
            riid: &iid
        ).Failed) {
            return false;
        }

        try {
            var allowTearing = 0;

            // CsWin32 generates CheckFeatureSupport as throwing (PreserveSig=false); an unrecognized feature throws.
            factory5->CheckFeatureSupport(
                Feature: DXGI_FEATURE.DXGI_FEATURE_PRESENT_ALLOW_TEARING,
                FeatureSupportDataSize: ((uint)sizeof(int)),
                pFeatureSupportData: &allowTearing
            );

            return (0 != allowTearing);
        } catch {
            return false;
        } finally {
            _ = ((IUnknown*)factory5)->Release();
        }
    }
    private void CreateSwapChain(nint commandQueue, nint windowHandle, uint width, uint height) {
        // Recompute the present/swap-chain flags from scratch — the compositor is a singleton reused across
        // Deactivate(Dispose)->Initialize cycles, and the flags below are OR-accumulated, so resetting here keeps a
        // re-activation from inheriting stale bits if the flag inputs ever vary per activation.
        m_swapChainFlags = DxgiSwapChainFlagFrameLatencyWaitableObject;
        m_presentFlags = 0;
        m_frameAccepted = false;
        m_displayKnown = false;

        PInvoke.CreateDXGIFactory2<IDXGIFactory4>(
            Flags: default,
            ppFactory: out var dxgiFactory
        ).ThrowIfFailed(operation: "CreateDXGIFactory2");

        try {
            // Immediate and Adaptive present need an ALLOW_TEARING swap chain (carried into Present too) AND a
            // display that supports tearing; detect once so Vsync/Mailbox are unaffected and the tearing modes degrade
            // to no-vsync when unsupported. Vsync/Mailbox leave both flags zero.
            if (
                TimesFromWaitable &&
                SupportsTearing(factory: dxgiFactory)
            ) {
                m_swapChainFlags |= DxgiSwapChainFlagAllowTearing;
                m_presentFlags = DxgiPresentAllowTearing;
            }

            var desc = new DXGI_SWAP_CHAIN_DESC1 {
                AlphaMode = DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_UNSPECIFIED,
                BufferCount = FrameCount,
                BufferUsage = DXGI_USAGE.DXGI_USAGE_RENDER_TARGET_OUTPUT,
                Flags = ((DXGI_SWAP_CHAIN_FLAG)m_swapChainFlags),
                Format = m_swapChainFormat,
                Height = height,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, },
                Scaling = DXGI_SCALING.DXGI_SCALING_STRETCH,
                SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_FLIP_DISCARD,
                Width = width,
            };

            IDXGISwapChain1* sc1 = null;

            dxgiFactory->CreateSwapChainForHwnd(
                hWnd: ((HWND)windowHandle),
                pDesc: in desc,
                pDevice: ((IUnknown*)commandQueue),
                pFullscreenDesc: null,
                pRestrictToOutput: null,
                ppSwapChain: &sc1
            );

            // Prevent DXGI from registering its own window-message hooks (alt-enter, WM_SIZE monitoring).
            // Without this, each swap chain creation installs hooks that DXGI defers removing until the
            // message pump runs — causing CreateSwapChainForHwnd to fail with E_ACCESSDENIED on repeated
            // activate/deactivate cycles before the deferred cleanup has been processed.
            dxgiFactory->MakeWindowAssociation(
                Flags: DXGI_MWA_FLAGS.DXGI_MWA_NO_WINDOW_CHANGES | DXGI_MWA_FLAGS.DXGI_MWA_NO_ALT_ENTER,
                WindowHandle: ((HWND)windowHandle)
            );

            try {
                IDXGISwapChain3* sc3 = null;
                var iid = IDXGISwapChain3.IID_Guid;

                ((IUnknown*)sc1)->QueryInterface(
                    ppvObject: ((void**)&sc3),
                    riid: &iid
                )
                    .ThrowIfFailed(operation: "IDXGISwapChain1::QueryInterface(IDXGISwapChain3)");
                m_swapChain = ((nint)sc3);

                // Cap the queue and take the waitable the host paces off. Closing any prior handle keeps a
                // re-created swap chain leak-free.
                CloseFrameLatencyWaitable();

                // CsWin32 generates this as a friendly void overload that throws on a failing HRESULT.
                sc3->SetMaximumFrameLatency(MaxLatency: MaximumFrameLatency);
                m_frameLatencyWaitable = sc3->GetFrameLatencyWaitableObject();
                m_frameLatencyWaitHandle = (m_frameLatencyWaitable.IsNull ? null : new BorrowedWaitHandle(handle: (nint)m_frameLatencyWaitable.Value));
            } finally {
                _ = ((IUnknown*)sc1)->Release();
            }
        } finally {
            _ = ((IUnknown*)dxgiFactory)->Release();
        }
    }
    private DisplayOutput Select(IReadOnlyCollection<DisplayOutput> reported, DisplayColorSpace requested) {
        // Every list offered holds SdrOutputs, so an output is always chosen.
        _ = DisplayOutput.TrySelect(
            chosen: out var chosen,
            preferredSdrFormat: m_preferredFormat,
            reported: reported,
            requested: requested
        );

        return chosen;
    }
    private void SetOutput(DisplayOutput output) {
        m_output = output;
        m_surfaceFormat = output.Format;
        m_swapChainFormat = DirectXGpuFormats.ToDxgiFormat(gpuPixelFormat: output.Format);
    }
    // Chooses what the swap chain, just created in SDR and holding no back buffer yet, presents: the requested HDR output
    // when the display reports it and the swap chain can present its color space, otherwise the SDR it was created in.
    private void SelectOutput() {
        var chosen = Select(
            reported: ReportedOutputs(),
            requested: m_requestedColorSpace
        );

        if (!chosen.IsHdr) {
            return;
        }

        var sdr = m_output;
        var swapChain = ((IDXGISwapChain3*)m_swapChain);
        var colorSpace = DirectXGpuFormats.ToDxgiColorSpace(colorSpace: chosen.ColorSpace);

        SetOutput(output: chosen);
        swapChain->ResizeBuffers(
            BufferCount: FrameCount,
            Height: m_height,
            NewFormat: m_swapChainFormat,
            SwapChainFlags: m_swapChainFlags,
            Width: m_width
        );
        swapChain->CheckColorSpaceSupport(
            ColorSpace: colorSpace,
            pColorSpaceSupport: out var support
        );

        if (0U != (support & ((uint)DXGI_SWAP_CHAIN_COLOR_SPACE_SUPPORT_FLAG.DXGI_SWAP_CHAIN_COLOR_SPACE_SUPPORT_FLAG_PRESENT))) {
            swapChain->SetColorSpace1(ColorSpace: colorSpace);

            return;
        }

        SetOutput(output: sdr);
        swapChain->ResizeBuffers(
            BufferCount: FrameCount,
            Height: m_height,
            NewFormat: m_swapChainFormat,
            SwapChainFlags: m_swapChainFlags,
            Width: m_width
        );
    }
    // The outputs the display the swap chain presents on reports: SDR always, and both HDR outputs when the display's
    // own color space is HDR10 (IDXGIOutput6::GetDesc1), which is how Windows reports HDR turned on. A display DXGI cannot
    // describe reports SDR alone.
    private List<DisplayOutput> ReportedOutputs() {
        var reported = new List<DisplayOutput>(collection: SdrOutputs);
        IDXGIOutput* output = null;
        IDXGIOutput6* output6 = null;

        try {
            ((IDXGISwapChain3*)m_swapChain)->GetContainingOutput(ppOutput: &output);

            var iid = IDXGIOutput6.IID_Guid;

            if (((IUnknown*)output)->QueryInterface(
                ppvObject: ((void**)&output6),
                riid: &iid
            ).Failed) {
                return reported;
            }

            if (DXGI_COLOR_SPACE_TYPE.DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020 == output6->GetDesc1().ColorSpace) {
                reported.Add(item: new DisplayOutput(
                    ColorSpace: DisplayColorSpace.Hdr10,
                    Format: DisplayOutput.HdrFormatOf(colorSpace: DisplayColorSpace.Hdr10)
                ));
                reported.Add(item: new DisplayOutput(
                    ColorSpace: DisplayColorSpace.ScRgb,
                    Format: DisplayOutput.HdrFormatOf(colorSpace: DisplayColorSpace.ScRgb)
                ));
            }
        } catch (COMException) {
            // No containing output (a window off every display) reports SDR alone.
        } finally {
            if (null != output6) {
                _ = ((IUnknown*)output6)->Release();
            }
            if (null != output) {
                _ = ((IUnknown*)output)->Release();
            }
        }

        return reported;
    }
    private void CreateRtvHeap(ID3D12Device* device) {
        m_rtvHeap = ((nint)DirectXDescriptorHeaps.Create(
            count: FrameCount,
            device: device,
            type: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV
        ));
        m_rtvStride = device->GetDescriptorHandleIncrementSize(DescriptorHeapType: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    }
    private void AcquireBackBuffers(ID3D12Device* device) {
        var swapChain = ((IDXGISwapChain3*)m_swapChain);
        var handle = GetCpuHeapStart(heap: ((ID3D12DescriptorHeap*)m_rtvHeap));
        var resourceIid = ID3D12Resource.IID_Guid;

        for (var i = 0u; (i < FrameCount); i++) {
            void* buffer;

            swapChain->GetBuffer(
                Buffer: i,
                ppSurface: &buffer,
                riid: &resourceIid
            );
            device->CreateRenderTargetView(
                DestDescriptor: handle,
                pDesc: null,
                pResource: ((ID3D12Resource*)buffer)
            );
            m_backBuffers[i] = ((nint)buffer);
            handle.ptr += m_rtvStride;
        }
    }
    private void ReleaseBackBuffers() {
        for (var i = 0; (i < m_backBuffers.Length); i++) {
            Release(pointer: ref m_backBuffers[i]);
        }
    }
    // Takes the display encode from the device's pass pipelines, for a render pass of one color attachment in the swap
    // chain's format; its vertex stage draws the fullscreen triangle from SV_VertexID, so the pipeline reads no vertex
    // input. It is waited for here, on this thread where no worker has started it: nothing reaches the window without it,
    // and the window's first frame is its wait screen (Puck.Launcher.HostWaitScreen), which must not queue behind the
    // pipelines and bakes a first start fills the pool with. The first present after it takes it (EnsureEncode).
    private void AcquireEncodePipeline(DirectXDeviceContext deviceContext) {
        m_encodeLease = m_pipelines.Acquire(
            device: deviceContext,
            key: SurfaceEncoder.Key(
                directX: true,
                renderPass: new GpuRenderPassDescription(Colors: [new GpuColorAttachment(
                    FinalLayout: GpuImageLayout.RenderTarget,
                    Format: m_surfaceFormat,
                    Load: GpuAttachmentLoad.Clear,
                    Store: GpuAttachmentStore.Store
                )])
            )
        );
        _ = m_encodeLease.Wait(cancellationToken: CancellationToken.None);
    }
    // Creates the encode group's pool as a range of the device's shader-visible heaps, admitted first like every other
    // owner's so a heap that cannot hold it refuses it by name, and allocates a set per ring slot, whose sampler and block
    // (the chosen output's, at the paper-white level) never change.
    private DirectXDescriptorSet[] AllocateEncodeSets(DirectXDeviceContext deviceContext, GpuPassPipeline encodePipeline) {
        var bindings = deviceContext.Services.Bindings;
        var group = GpuDescriptorPoolSizes.ForGroups(groups: DisplayEncodeLayout.Layout.Groups);
        var sizes = group;

        for (var slot = 1; (slot < FrameCount); slot++) {
            sizes += group;
        }

        GpuDescriptorPoolSizes[] pools = [sizes];

        if (!bindings.CanAdmit(
            owner: EncodeOwner,
            pools: pools,
            refusal: out var refusal
        )) {
            throw new GpuDescriptorHeapRefusalException(message: refusal);
        }

        m_bindings = bindings;
        m_encodePool = bindings.CreatePool(
            name: new GpuObjectName(
                owner: EncodeOwner,
                part: "pool"
            ),
            sizes: in pools[0]
        );
        var sampler = bindings.CreateSampler(filter: GpuSamplerFilter.Linear);
        var sets = new DirectXDescriptorSet[FrameCount];

        m_encodeBlock = SurfaceEncoder.CreateBlock(
            gpu: deviceContext.Services,
            name: new GpuObjectName(
                owner: EncodeOwner,
                part: "block"
            ),
            output: m_output,
            paperWhiteNits: m_paperWhiteNits
        );

        for (var slot = 0; (slot < FrameCount); slot++) {
            m_encodeSets[slot] = bindings.AllocateSet(
                descriptorSetLayoutHandle: encodePipeline.GroupLayoutHandles[((int)DisplayEncodeLayout.Group)],
                name: new GpuObjectName(
                    index: slot,
                    owner: EncodeOwner,
                    part: "set"
                ),
                poolHandle: m_encodePool
            );
            bindings.WriteSampler(
                arrayElement: 0U,
                binding: DisplayEncodeLayout.SamplerBinding,
                descriptorSetHandle: m_encodeSets[slot],
                samplerHandle: sampler
            );
            bindings.WriteConstantBuffer(
                arrayElement: 0U,
                binding: DisplayEncodeLayout.BlockBinding,
                bufferHandle: m_encodeBlock.BufferHandle,
                bufferSize: m_encodeBlock.SizeBytes,
                descriptorSetHandle: m_encodeSets[slot]
            );
            // A fresh set has no source written yet; the slot's next Blit writes one.
            m_lastEncodedViews[slot] = 0;
            sets[slot] = ((DirectXDescriptorSet)GCHandle.FromIntPtr(value: m_encodeSets[slot]).Target!);
        }

        return sets;
    }
    private void CreateCommandInfrastructure(ID3D12Device* device) {
        m_commandCalls = new DirectXDeviceCommandCalls(device: device);

        for (var i = 0u; (i < FrameCount); i++) {
            device->CreateCommandAllocator<ID3D12CommandAllocator>(
                ppCommandAllocator: out var allocator,
                type: D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT
            );
            m_commandAllocators[i] = ((nint)allocator);

            device->CreateCommandList<ID3D12GraphicsCommandList>(
                nodeMask: 0,
                pCommandAllocator: allocator,
                pInitialState: null,
                ppCommandList: out var commandList,
                type: D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT
            );
            m_commandLists[i] = ((nint)commandList);
            DirectXCommandCalls.Close(
                calls: new DirectXDeviceCommandCalls(device: device),
                commandList: commandList
            );

            // A fresh allocator has nothing recorded against it yet, so its slot needs no wait before first use.
            m_frameFenceValues[i] = 0;
        }

        device->CreateFence<ID3D12Fence>(
            Flags: default,
            InitialValue: 0,
            ppFence: out var frameFence
        );
        m_frameFence = ((nint)frameFence);
        m_nextFrameFenceValue = 1;
        m_frameFenceEvent = PInvoke.CreateEvent(
            bInitialState: false,
            bManualReset: false,
            lpEventAttributes: ((SECURITY_ATTRIBUTES*)null),
            lpName: default(PCWSTR)
        );

        if (m_frameFenceEvent.IsNull) {
            throw new DirectXException(
                operation: "CreateEventW",
                result: Marshal.GetHRForLastWin32Error()
            );
        }
    }
}
