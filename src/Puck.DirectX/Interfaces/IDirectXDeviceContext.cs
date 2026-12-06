using System.Runtime.Versioning;
using Puck.DirectX.Interop;

namespace Puck.DirectX.Interfaces;

/// <summary>
/// Exposes the core Direct3D 12 objects a host establishes — the device and its direct command queue — as a
/// single shared context for the producers and hosts built on top of them. This is the Direct3D 12 peer of
/// <c>IVulkanDeviceContext</c>: published through the host capability seam so a DirectX node resolves its
/// device the same way a Vulkan node resolves its own, letting a developer choose the backend without the
/// node layer changing.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public interface IDirectXDeviceContext {
    /// <summary>Gets the packed LUID (<c>ID3D12Device::GetAdapterLuid</c>) of the adapter the device was created on —
    /// the value a foreign backend matches to share resources on the same GPU. Additive: Puck.World's D3D12-host GPU
    /// capture transport opens its window/monitor capture on this adapter so its shared textures import cross-API.</summary>
    long AdapterLuid { get; }
    /// <summary>Gets the native <c>ID3D12CommandQueue</c> handle work is submitted to. Every submission the device's
    /// queue submitter has deferred in an open batch reaches the queue before the handle is returned, so an execute,
    /// signal or drain put on it follows them.</summary>
    nint CommandQueueHandle { get; }
    /// <summary>Gets the owning Direct3D 12 device, read bare only on the thread that recreates and disposes the context;
    /// a creation reaches it through <see cref="HoldDevice"/>.</summary>
    DirectXDevice Device { get; }
    /// <summary>Holds the current device, its heaps and its pipeline library for one creation on any thread, so the
    /// context's release waits for the creation before it frees them.</summary>
    /// <returns>The hold, which the creation disposes once, after its last call into the device.</returns>
    /// <exception cref="ObjectDisposedException">The context is disposed or being disposed.</exception>
    /// <exception cref="DeviceLostException">The device is being released for a recreation.</exception>
    DirectXDeviceHold HoldDevice();
    /// <summary>Gets the feature level the device was created with.</summary>
    DirectXFeatureLevel FeatureLevel { get; }
    /// <summary>Gets a value indicating whether the context has been fully initialized.</summary>
    bool IsInitialized { get; }
    /// <summary>Gets the device-local memory counts (<c>memory.directx</c>) every resource on this device joins, or
    /// <see langword="null"/> when nothing is counted.</summary>
    GpuDeviceMemoryWork? Memory { get; }
}
