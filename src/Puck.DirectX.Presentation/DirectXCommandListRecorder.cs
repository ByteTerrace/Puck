using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D12;

namespace Puck.DirectX.Presentation;

/// <summary>
/// Default <see cref="IDirectXCommandListRecorder"/> for Direct3D 12: moves the back buffer to the
/// render-target layout, clears it, sets up the RTV, viewport, scissor, and primitive topology, replays each
/// <see cref="DirectXDrawCommand"/> (binding the pipeline, the view and sampler heaps, and the group's view and sampler
/// tables as indicated by non-zero fields), then moves it back to the present layout.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXCommandListRecorder : IDirectXCommandListRecorder {
    /// <inheritdoc/>
    /// <remarks>Compiled without optimization. The pinned .NET 11 JIT optimizes this loop into code whose GC info
    /// reports the command list's <c>this</c> byref live in a callee-saved register across the inline P/Invoke
    /// transition of a COM call, and a collection that walks the thread while it is inside that call reads the register
    /// through a null location and ends the process with <c>Internal CLR error (0x80131506)</c>. Unoptimized code keeps
    /// no GC pointer in a register across the call. The contributing guide's toolchain hazards say how to check a
    /// build for the pattern before removing the attribute.</remarks>
    [MethodImpl(MethodImplOptions.NoOptimization)]
    public void RecordBackBuffer(
        nint commandListHandle,
        nint backBufferHandle,
        nint rtvCpuHandle,
        uint viewportWidth,
        uint viewportHeight,
        IReadOnlyList<DirectXDrawCommand> drawCommands
    ) {
        var commandList = ((ID3D12GraphicsCommandList*)commandListHandle);
        var backBuffer = ((ID3D12Resource*)backBufferHandle);

        var toRenderTarget = DirectXBarriers.Present(
            backBuffer: backBuffer,
            toPresent: false
        );

        DirectXBarriers.Record(
            barriers: new ReadOnlySpan<D3D12_TEXTURE_BARRIER>(reference: in toRenderTarget),
            commandList: commandList
        );

        var rtv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = ((nuint)rtvCpuHandle), };

        commandList->OMSetRenderTargets(
            NumRenderTargetDescriptors: 1,
            RTsSingleHandleToDescriptorRange: false,
            pDepthStencilDescriptor: null,
            pRenderTargetDescriptors: &rtv
        );

        // Every frame starts from opaque black, as the Vulkan present pass's load clears it, so an empty list presents a
        // cleared frame and nothing a flip-discard back buffer kept from an earlier present shows through.
        // In this unoptimized method a constant span initializer asks the runtime for
        // a field handle on every present. Write the four values straight to the stack.
        var clearColor = stackalloc float[4];
        clearColor[0] = clearColor[1] = clearColor[2] = 0f;
        clearColor[3] = 1f;

        commandList->ClearRenderTargetView(
            ColorRGBA: clearColor,
            NumRects: 0,
            RenderTargetView: rtv,
            pRects: null
        );

        var viewport = new D3D12_VIEWPORT {
            Height = viewportHeight,
            MaxDepth = 1f,
            MinDepth = 0f,
            TopLeftX = 0f,
            TopLeftY = 0f,
            Width = viewportWidth,
        };
        var scissor = new Windows.Win32.Foundation.RECT {
            bottom = ((int)viewportHeight),
            left = 0,
            right = ((int)viewportWidth),
            top = 0,
        };

        commandList->RSSetViewports(
            NumViewports: 1,
            pViewports: &viewport
        );
        commandList->RSSetScissorRects(
            NumRects: 1,
            pRects: &scissor
        );
        commandList->IASetPrimitiveTopology(PrimitiveTopology: D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);

        // A command binds at most one view heap and one sampler heap.
        var heaps = stackalloc ID3D12DescriptorHeap*[2];
        nint currentPso = 0;
        nint currentRootSig = 0;

        for (var index = 0; index < drawCommands.Count; index++) {
            var command = drawCommands[index];
            // A zero handle on a field means "leave the currently bound state unchanged" (see the doc). The pipeline
            // layout's group supplies the view and sampler tables' root parameter indices, so the tables require a
            // layout; the heaps bind independently of it, together in one call as Direct3D 12 requires.
            DirectXGroupLayout? group = null;

            if (command.PipelineLayoutHandle != 0) {
                var layout = ((DirectXPipelineLayout)GCHandle.FromIntPtr(value: command.PipelineLayoutHandle).Target!);

                if (
                    (layout.PsoHandle != currentPso) ||
                    (layout.RootSignatureHandle != currentRootSig)
                ) {
                    commandList->SetGraphicsRootSignature(pRootSignature: ((ID3D12RootSignature*)layout.RootSignatureHandle));
                    commandList->SetPipelineState(pPipelineState: ((ID3D12PipelineState*)layout.PsoHandle));
                    currentPso = layout.PsoHandle;
                    currentRootSig = layout.RootSignatureHandle;
                }
                if (
                    (command.Group < layout.GroupHandles.Length) &&
                    (layout.GroupHandles[command.Group] != 0)
                ) {
                    group = ((DirectXGroupLayout)GCHandle.FromIntPtr(value: layout.GroupHandles[command.Group]).Target!);
                }
            }

            var heapCount = 0U;

            if (command.ViewHeapHandle != 0) {
                heaps[heapCount++] = ((ID3D12DescriptorHeap*)command.ViewHeapHandle);
            }
            if (command.SamplerHeapHandle != 0) {
                heaps[heapCount++] = ((ID3D12DescriptorHeap*)command.SamplerHeapHandle);
            }
            if (heapCount != 0) {
                commandList->SetDescriptorHeaps(
                    NumDescriptorHeaps: heapCount,
                    ppDescriptorHeaps: heaps
                );
            }
            if (
                (command.ViewTableGpuHandle != 0) &&
                (group is { ViewTableIndex: >= 0 })
            ) {
                commandList->SetGraphicsRootDescriptorTable(
                    BaseDescriptor: new D3D12_GPU_DESCRIPTOR_HANDLE { ptr = command.ViewTableGpuHandle, },
                    RootParameterIndex: ((uint)group.ViewTableIndex)
                );
            }
            if (
                (command.SamplerTableGpuHandle != 0) &&
                (group is { SamplerTableIndex: >= 0 })
            ) {
                commandList->SetGraphicsRootDescriptorTable(
                    BaseDescriptor: new D3D12_GPU_DESCRIPTOR_HANDLE { ptr = command.SamplerTableGpuHandle, },
                    RootParameterIndex: ((uint)group.SamplerTableIndex)
                );
            }

            var p = command.DrawParameters;

            commandList->DrawInstanced(
                VertexCountPerInstance: p.VertexCount,
                InstanceCount: p.InstanceCount,
                StartVertexLocation: p.StartVertexLocation,
                StartInstanceLocation: p.StartInstanceLocation
            );
        }

        var toPresent = DirectXBarriers.Present(
            backBuffer: backBuffer,
            toPresent: true
        );

        DirectXBarriers.Record(
            barriers: new ReadOnlySpan<D3D12_TEXTURE_BARRIER>(reference: in toPresent),
            commandList: commandList
        );
    }
}
