using System.Runtime.Versioning;
using Puck.Abstractions.Waiting;
using Windows.Win32.Graphics.Direct3D12;

namespace Puck.DirectX.Interop;

/// <summary>
/// One creation's hold on a <see cref="DirectXDeviceContext"/>'s current device (<see cref="DirectXDeviceContext.HoldDevice"/>):
/// the device, the heaps it places resources in and its pipeline library as they stood when the hold was taken, which
/// stay alive until the hold is disposed. Every call the creation makes into the device goes through <see cref="Device"/>,
/// never through the context again, so a creation cannot reach a device that replaced the one it holds; the heaps and the
/// library are reachable only through a hold.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public readonly unsafe struct DirectXDeviceHold : IDisposable {
    private readonly ReleaseGate.Hold m_hold;

    internal DirectXDeviceHold(ID3D12Device* device, DirectXHeapArena heapArena, ReleaseGate.Hold hold, DirectXPipelineLibrary? pipelineLibrary) {
        Device = device;
        HeapArena = heapArena;
        PipelineLibrary = pipelineLibrary;
        m_hold = hold;
    }

    /// <summary>Gets the held <c>ID3D12Device</c>.</summary>
    public ID3D12Device* Device { get; }
    /// <summary>Gets the heaps the held device places its buffers and images in (<see cref="DirectXHeapArena"/>), freed
    /// with the device.</summary>
    public DirectXHeapArena HeapArena { get; }
    /// <summary>Gets the held device's pipeline library, or <see langword="null"/> when the device creates pipelines
    /// uncached.</summary>
    public DirectXPipelineLibrary? PipelineLibrary { get; }

    /// <summary>Releases the hold; a recreation or disposal waiting for it may then release the device.</summary>
    public void Dispose() => m_hold.Dispose();
}
