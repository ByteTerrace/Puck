using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.Abstractions;
using Puck.DirectX.Apis;
using Puck.DirectX.Interop;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.System.Com;

namespace Puck.DirectX;

/// <summary>
/// Writes a Direct3D 12 queue's breadcrumbs (<see cref="GpuQueueBreadcrumbs"/>) with
/// <c>ID3D12GraphicsCommandList2::WriteBufferImmediate</c> into a readback-heap buffer, which stays mapped and which the
/// host reads while the queue is still running: <see cref="GpuBreadcrumbPoint.Began"/> is <c>MARKER_IN</c>, written once
/// every earlier command on the queue has started, and <see cref="GpuBreadcrumbPoint.Completed"/> is <c>MARKER_OUT</c>,
/// written once every earlier command has completed. Each command buffer's handle is a
/// <see cref="DirectXCommandBufferState"/> token, whose enhanced list implements the call.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXBreadcrumbWriter : IGpuBreadcrumbWriter {
    private DirectXBreadcrumbWriter() { }

    /// <summary>Opens the breadcrumbs of a device's direct queue: a readback buffer of
    /// <see cref="GpuQueueBreadcrumbs.SizeBytes"/>, when the device's direct lists write buffers immediately
    /// (<c>D3D12_FEATURE_DATA_D3D12_OPTIONS3::WriteBufferImmediateSupportFlags</c>).</summary>
    /// <param name="device">The device.</param>
    /// <param name="memory">The device's memory counts the buffer is counted in, or <see langword="null"/>.</param>
    /// <returns>The breadcrumbs, or <see langword="null"/> when the device cannot write them; the line written to the
    /// diagnostics says which.</returns>
    /// <exception cref="DirectXException">The buffer could not be created or mapped.</exception>
    public static GpuQueueBreadcrumbs? Open(ID3D12Device* device, GpuDeviceMemoryWork? memory) {
        var options = default(D3D12_FEATURE_DATA_D3D12_OPTIONS3);
        var supported = false;

        try {
            device->CheckFeatureSupport(
                Feature: D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS3,
                FeatureSupportDataSize: ((uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS3)),
                pFeatureSupportData: &options
            );
            supported = ((options.WriteBufferImmediateSupportFlags & D3D12_COMMAND_LIST_SUPPORT_FLAGS.D3D12_COMMAND_LIST_SUPPORT_FLAG_DIRECT) != 0);
        } catch (COMException) {
            // A runtime that does not know options 3 has no WriteBufferImmediate either.
        }

        EngineDiagnostics.For(source: "Puck.DirectX")?.WriteLine(value: (supported
            ? "[d3d12] queue breadcrumbs live: each command scope writes its open and close (WriteBufferImmediate), which a stalled fence wait reads"
            : "[d3d12] queue breadcrumbs unavailable: the device's direct lists do not write buffers immediately"));
        if (!supported) { return null; }

        var buffer = DirectXBuffers.Create(
            device: device,
            family: GpuQueueBreadcrumbs.BufferName.MemoryFamily(),
            heapType: D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
            initialState: D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
            memory: memory,
            sizeBytes: GpuQueueBreadcrumbs.SizeBytes
        );
        IGpuReadbackBuffer? readback = null;

        try {
            var mapped = DirectXCommandCalls.Map(
                calls: new DirectXDeviceCommandCalls(device: device),
                family: GpuQueueBreadcrumbs.BufferName.MemoryFamily(),
                resource: buffer,
                sizeBytes: GpuQueueBreadcrumbs.SizeBytes
            );

            // Zero means "nothing yet"; a readback heap's first contents are not promised.
            new Span<byte>(pointer: mapped, length: ((int)GpuQueueBreadcrumbs.SizeBytes)).Clear();
            readback = new DirectXGpuReadbackBuffer(
                bufferHandle: ((nint)buffer),
                mapped: mapped,
                memory: memory,
                sizeBytes: GpuQueueBreadcrumbs.SizeBytes
            );

            return new GpuQueueBreadcrumbs(
                buffer: readback,
                labels: new GpuLabelTable(),
                queue: "d3d12 direct",
                source: "Puck.DirectX",
                writer: new DirectXBreadcrumbWriter()
            );
        } catch {
            if (readback is not null) {
                readback.Dispose();
            } else {
                DirectXDeviceMemory.CountReleased(memory: memory, resource: ((nint)buffer));
                _ = ((IUnknown*)buffer)->Release();
            }

            throw;
        }
    }

    /// <inheritdoc/>
    public void Write(nint commandBuffer, nint buffer, uint offsetBytes, GpuBreadcrumbPoint point, uint label, uint sequence) {
        var address = (((ID3D12Resource*)buffer)->GetGPUVirtualAddress() + offsetBytes);
        var mode = ((point == GpuBreadcrumbPoint.Began)
            ? D3D12_WRITEBUFFERIMMEDIATE_MODE.D3D12_WRITEBUFFERIMMEDIATE_MODE_MARKER_IN
            : D3D12_WRITEBUFFERIMMEDIATE_MODE.D3D12_WRITEBUFFERIMMEDIATE_MODE_MARKER_OUT);
        var parameters = stackalloc D3D12_WRITEBUFFERIMMEDIATE_PARAMETER[2];
        var modes = stackalloc D3D12_WRITEBUFFERIMMEDIATE_MODE[2];

        parameters[0] = new D3D12_WRITEBUFFERIMMEDIATE_PARAMETER { Dest = address, Value = label };
        parameters[1] = new D3D12_WRITEBUFFERIMMEDIATE_PARAMETER { Dest = (address + sizeof(uint)), Value = sequence };
        modes[0] = mode;
        modes[1] = mode;
        ((ID3D12GraphicsCommandList7*)DirectXCommandBufferState.Decode(commandBufferHandle: commandBuffer).EnhancedCommandList)->WriteBufferImmediate(
            Count: 2U,
            pModes: modes,
            pParams: parameters
        );
    }
}
