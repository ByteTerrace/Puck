using System.Runtime.Versioning;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Windowing;
using Puck.DirectX.Interop;
using Puck.Shaders;

namespace Puck.DirectX.Presentation;

/// <summary>
/// The Direct3D 12 <see cref="ISurfacePresenter"/>: a thin facade over <see cref="DirectXSurfaceCompositor"/>
/// (the DXGI swap chain and fullscreen display encode), routed through the shared <see cref="DirectXDeviceContext"/>.
/// The host loop drives <see cref="Present(Surface)"/> through the backend-neutral seam, and that is the whole of what
/// this presenter records: one fullscreen encode of the surface handed to it. Compositing happens BEFORE the surface
/// arrives — the render graph's root places every view and pane into one image — so the presenter never sees more than
/// one draw. The compositor's multi-draw overload exists for that case and nothing drives it.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed class DirectXSurfacePresenter : ISurfacePresenter, IPresentSurfaceReadback, IPresentTimingFeedback, ISwapChainPacing, IDeviceLostRecoverable {
    private readonly DirectXSurfaceCompositor m_compositor;
    private readonly PresentationCapture m_capture;
    private readonly DirectXDeviceContext m_deviceContext;

    /// <summary>Initializes a new instance of the <see cref="DirectXSurfacePresenter"/> class.</summary>
    /// <param name="deviceContext">The shared device and command queue, whose services create the lazily armed capture
    /// readback, encoder and shared-surface importer.</param>
    /// <param name="compositor">The DXGI swap chain and display-encode pipeline.</param>
    /// <param name="pipelines">The composition's pass pipelines, which a capture's display encode is an entry of.</param>
    /// <exception cref="ArgumentNullException"><paramref name="deviceContext"/>, <paramref name="compositor"/> or
    /// <paramref name="pipelines"/> is <see langword="null"/>.</exception>
    public DirectXSurfacePresenter(DirectXDeviceContext deviceContext, DirectXSurfaceCompositor compositor, GpuPassPipelineCache pipelines) {
        ArgumentNullException.ThrowIfNull(compositor);
        ArgumentNullException.ThrowIfNull(deviceContext);
        ArgumentNullException.ThrowIfNull(pipelines);

        m_capture = new PresentationCapture(
            device: deviceContext,
            directX: true,
            pipelines: pipelines
        );
        m_compositor = compositor;
        m_deviceContext = deviceContext;
    }

    /// <inheritdoc/>
    public DisplayOutput? Output => m_compositor.Output;

    /// <inheritdoc/>
    public void Activate(NativeSurfaceBinding binding, uint width, uint height) {
        // The contract is "safe to call repeatedly — each call replaces any previously acquired resources",
        // so release any prior activation before re-acquiring.
        Deactivate();
        m_compositor.Initialize(
            binding: binding,
            deviceContext: m_deviceContext,
            height: height,
            width: width
        );
    }
    /// <inheritdoc/>
    /// <remarks>The device's queued presents may read the swap chain and the encode, so the release follows a teardown
    /// drain (<see cref="GpuTeardown"/>): a device drained or proven lost lets them go; one neither by the teardown's
    /// deadline keeps the compositor with the device until the process exits.</remarks>
    public void Deactivate() {
        if (m_deviceContext.IsInitialized && (GpuTeardown.Drain(device: m_deviceContext) == GpuTeardownOutcome.Kept)) {
            GpuTeardown.Keep(closure: m_compositor, owner: "the Direct3D 12 swap chain and its encode");

            return;
        }

        m_capture.Release();
        m_compositor.Dispose();
    }
    /// <inheritdoc/>
    public void BeginFrame(uint width, uint height) {
        m_compositor.BeginFrame(
            deviceContext: m_deviceContext,
            height: height,
            width: width
        );
    }
    /// <inheritdoc/>
    public bool Present(Surface surface) => m_compositor.Blit(
        deviceContext: m_deviceContext,
        surface: surface
    );
    /// <inheritdoc/>
    /// <remarks>Waits on the swap chain's frame-latency waitable object, at a maximum frame latency of two, so one presented frame stays queued; only a
    /// <see cref="PresentMode.Vsync"/> swap chain paces, at a sync interval of <paramref name="refreshesPerPresent"/>.</remarks>
    public bool TryWaitForFrame(uint refreshesPerPresent, TimeSpan serviceFor) => m_compositor.TryWaitForFrame(refreshesPerPresent: refreshesPerPresent, serviceFor: serviceFor);
    /// <inheritdoc/>
    public Surface ReadSurface(Surface surface) => m_capture.ReadSurface(surface: surface);
    /// <inheritdoc/>
    public void RecoverFromDeviceLoss(NativeSurfaceBinding binding, uint width, uint height) {
        // Release the compositor's swap chain / heaps / encode resources on the OLD (removed) device — COM Release is safe
        // on a removed device's objects, and these are not recreated by the device context. Then recreate the device IN
        // PLACE (preserving the shared capability's identity so the compute node resolving it stays valid), and
        // re-initialize the compositor against the new device. The render root rebuilds its own resources next frame.
        m_capture.Release();
        m_compositor.Dispose();

        // A swap chain the returning adapter cannot back yet is the same wait as an absent adapter: Recreate's one retry
        // rule, which the offscreen host's rebuild follows too.
        m_deviceContext.Recreate(reinitialize: () => m_compositor.Initialize(
            binding: binding,
            deviceContext: m_deviceContext,
            height: height,
            width: width
        ));
    }

    /// <inheritdoc/>
    public PresentTimingSample LastPresentTiming =>
        (m_compositor.TryGetPresentTiming(
            presentCount: out var presentCount,
            presentQpcTicks: out var presentQpcTicks
        )
            ? new PresentTimingSample(
                PresentCount: presentCount,
                PresentTimestampTicks: presentQpcTicks
            )
            : PresentTimingSample.Unavailable
        );

    /// <inheritdoc/>
    public void Dispose() {
        Deactivate();
    }
}
