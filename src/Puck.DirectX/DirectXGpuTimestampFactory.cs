using System.Runtime.Versioning;
using Puck.DirectX.Interop;
using Puck.DirectX.Apis;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.System.Com;

namespace Puck.DirectX;

/// <summary>Creates timestamp heaps on the direct queue, using that queue's actual timestamp frequency.</summary>
/// <param name="deviceContext">The owning device context.</param>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXGpuTimestampFactory(DirectXDeviceContext deviceContext) : IGpuTimestampFactory {
    /// <inheritdoc/>
    public IGpuTimestampPool? Create(uint count, in GpuObjectName name) {
        ArgumentOutOfRangeException.ThrowIfZero(value: count);
        // The queue is read for its timestamp frequency alone, which submits nothing, so it must not split the frame's open
        // batch: a heap made while the batch is open (a shadow entry built during a residency's upload) would otherwise
        // re-arm the batch's fence behind its own outstanding submission.
        var queue = ((ID3D12CommandQueue*)deviceContext.SubmissionQueueHandle);
        var heap = DirectXCommandCalls.CreateTimestampHeap(calls: DirectXDeviceCommandCalls.Of(deviceContext: deviceContext),
            queue: queue, count: count, frequency: out var frequency);

        if (heap is null) { return null; }

        IGpuReadbackBuffer? values = null;

        try {
            deviceContext.Services.Naming.Name(handle: ((nint)heap), kind: GpuObjectKind.TimestampPool, name: in name);
            // A readback heap stays in COPY_DEST for its life, so the host reads what a resolve wrote once its fence signals
            // with no barrier between.
            values = new DirectXGpuBufferFactory(deviceContext: deviceContext).CreateReadback(name: in name, sizeBytes: (count * ((ulong)sizeof(ulong))));
        } catch {
            values?.Dispose();
            _ = heap->Release();
            throw;
        }
        return new Pool(frequency: frequency, handle: ((nint)heap), values: values);
    }

    // The query heap and the readback memory its queries resolve into, query i at byte 8i.
    private sealed class Pool(nint handle, ulong frequency, IGpuReadbackBuffer values) : IGpuTimestampPool {
        private nint m_handle = handle;

        public double NanosecondsPerTick => (1_000_000_000.0 / frequency);
        public uint ValidBits => 64;

        public void Reset(nint command, uint first, uint count) { }
        public void Write(nint command, uint index) => List(command: command)->EndQuery(Index: index, Type: D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, pQueryHeap: ((ID3D12QueryHeap*)m_handle));
        public void Resolve(nint command, uint first, uint count) =>
            List(command: command)->ResolveQueryData(AlignedDestinationBufferOffset: (first * ((ulong)sizeof(ulong))), NumQueries: count, StartIndex: first, Type: D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, pDestinationBuffer: ((ID3D12Resource*)values.BufferHandle), pQueryHeap: ((ID3D12QueryHeap*)m_handle));
        public bool TryRead(uint first, Span<ulong> destination) {
            values.Read(destination: System.Runtime.InteropServices.MemoryMarshal.AsBytes(span: destination), sourceOffsetBytes: (first * ((ulong)sizeof(ulong))));
            return true;
        }

        private static ID3D12GraphicsCommandList* List(nint command) => ((ID3D12GraphicsCommandList*)DirectXCommandBufferState.Decode(commandBufferHandle: command).CommandList);

        public void Dispose() {
            if (m_handle != 0) { _ = ((IUnknown*)m_handle)->Release(); m_handle = 0; }
            values.Dispose();
        }
    }
}
