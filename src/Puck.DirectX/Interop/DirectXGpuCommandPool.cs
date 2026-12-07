using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.DirectX.Apis;
using Puck.DirectX.Interfaces;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.System.Com;

namespace Puck.DirectX.Interop;

/// <summary>
/// A Direct3D 12 <see cref="IGpuCommandPool"/>: a DIRECT command allocator and command list (initially
/// closed), packed into a <see cref="DirectXCommandBufferState"/> GCHandle token the recorder records into.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXGpuCommandPool : IGpuCommandPool {
    private readonly GCHandle m_token;

    private bool m_disposed;

    /// <summary>Initializes a new instance, creating the command allocator and list.</summary>
    public DirectXGpuCommandPool(IDirectXDeviceContext deviceContext) {
        ArgumentNullException.ThrowIfNull(deviceContext);

        m_token = GCHandle.Alloc(value: Create(deviceContext: deviceContext));
    }

    /// <inheritdoc/>
    public nint CommandBufferHandle => GCHandle.ToIntPtr(value: m_token);

    /// <summary>Replaces a command buffer's allocator and list with new ones, in place, so the buffer's handle stays
    /// valid. A list whose <c>Close</c> failed holds an invalid recording, and the runtime may refuse its reset and its
    /// allocator's as well, so recording on the same pair again could never recover. The new pair is made first: a
    /// failure to make it leaves the old one untouched.</summary>
    /// <param name="state">The command buffer's state.</param>
    /// <param name="deviceContext">The device the buffer belongs to.</param>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">The new pair could not be made.</exception>
    internal static void Replace(DirectXCommandBufferState state, IDirectXDeviceContext deviceContext) {
        var fresh = Create(deviceContext: deviceContext);

        Release(state: state);
        state.Allocator = fresh.Allocator;
        state.BarrierDepth = 0;
        state.CommandList = fresh.CommandList;
        state.CurrentFramebuffer = null;
        state.EnhancedCommandList = fresh.EnhancedCommandList;
        state.PendingBarriers.Clear();
    }

    /// <inheritdoc/>
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        m_disposed = true;

        if (m_token.IsAllocated) {
            Release(state: ((DirectXCommandBufferState)m_token.Target!));
            m_token.Free();
        }
    }

    // A command buffer's state over a new allocator and list, the list closed as a pool hands it out. Held, since a
    // replacement (Replace) is made by whichever thread records into the buffer.
    private static DirectXCommandBufferState Create(IDirectXDeviceContext deviceContext) {
        using var hold = deviceContext.HoldDevice();
        var calls = new DirectXDeviceCommandCalls(device: hold.Device);
        var commandList = DirectXCommandCalls.CreateCommandList(
            allocator: out var commandAllocator,
            calls: calls,
            type: D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT
        );

        DirectXCommandCalls.Close(
            calls: calls,
            commandList: commandList
        );

        var result = ((IUnknown*)commandList)->QueryInterface(ppvObject: out ID3D12GraphicsCommandList7* enhanced);
        if (result.Failed) {
            _ = ((IUnknown*)commandList)->Release();
            _ = ((IUnknown*)commandAllocator)->Release();
            throw new DirectXException(operation: "ID3D12GraphicsCommandList7", result: result.Value);
        }

        return new DirectXCommandBufferState {
            EnhancedCommandList = (nint)enhanced,
            Allocator = ((nint)commandAllocator),
            CommandList = ((nint)commandList),
        };
    }
    private static void Release(DirectXCommandBufferState state) {
        if (0 != state.EnhancedCommandList) {
            _ = ((IUnknown*)state.EnhancedCommandList)->Release();
            state.EnhancedCommandList = 0;
        }

        if (0 != state.CommandList) {
            _ = ((IUnknown*)state.CommandList)->Release();
            state.CommandList = 0;
        }

        if (0 != state.Allocator) {
            _ = ((IUnknown*)state.Allocator)->Release();
            state.Allocator = 0;
        }
    }
}
